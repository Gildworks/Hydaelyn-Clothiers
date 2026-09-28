namespace Hydaelyn_Clothiers.Services.Models

open System.Collections.Generic
open System.Text.RegularExpressions

open Hydaelyn_Clothiers.Services.EquipSlot

open Serilog

open xivModdingFramework.Items.DataContainers
open xivModdingFramework.Items.Interfaces
open xivModdingFramework.Models.DataContainers
open xivModdingFramework.Models.FileTypes
open xivModdingFramework.Models.Helpers


// Interprets the EQP (equipment parameter) flags of everything worn to decide what
// stays visible: helmets hide hair, robes hide leg gear, long gloves hide forearms,
// and so on. Slot-level results hide whole models; mesh-level results trim parts.
module VisibilityFlags =

    // The full flag values seen across the outfit, and the subset that demands a
    // change (Hide-flags that are set, Show-flags that are cleared, minus conflicts)
    type ActiveFlags =
        {
            All     : Map<EquipmentParameterFlag, bool>
            Used    : Map<EquipmentParameterFlag, bool>
        }

    let empty : ActiveFlags = { All = Map.empty; Used = Map.empty }


    let private isSet (flags: Map<EquipmentParameterFlag, bool>) (flag: EquipmentParameterFlag) =
        flags |> Map.tryFind flag |> Option.defaultValue false

    // Show-flags suppress something only when present *and* cleared
    let private isCleared (flags: Map<EquipmentParameterFlag, bool>) (flag: EquipmentParameterFlag) =
        flags |> Map.tryFind flag = Some false


    // A flag that trims another slot's model means nothing when that slot is not
    // being drawn at all: a glove that is not rendered should not still be
    // shortening the sleeve above it.
    //
    // Only these three cancellations survive, and each has a reason outside of
    // taste -- two follow from the slot being hidden outright, and the third is
    // stated in the framework's own note on the flag ("Overrides Bit 41 & 42
    // When set"). The glove-length and boot-length cancellations that used to
    // sit here were guesses, and under the directional rules below the flags
    // they cancelled act on different models anyway, so they could only ever
    // have suppressed trimming that was correct.
    let private resolveConflicts (allFlags: Map<EquipmentParameterFlag, bool>) (used: Map<EquipmentParameterFlag, bool>) =
        let removeIf condition flag (flags: Map<EquipmentParameterFlag, bool>) =
            if condition then flags |> Map.remove flag else flags

        used
        |> removeIf (isCleared allFlags EquipmentParameterFlag.BodyShowHand) EquipmentParameterFlag.HandHideElbow
        |> removeIf (isCleared allFlags EquipmentParameterFlag.BodyShowHand) EquipmentParameterFlag.HandHideForearm
        |> removeIf (isCleared allFlags EquipmentParameterFlag.LegShowFoot) EquipmentParameterFlag.FootHideKnee
        |> removeIf (isCleared allFlags EquipmentParameterFlag.LegShowFoot) EquipmentParameterFlag.FootHideCalf
        |> removeIf (isSet allFlags EquipmentParameterFlag.HeadShowHairOverride) EquipmentParameterFlag.HeadHideHair
        |> removeIf (isSet allFlags EquipmentParameterFlag.HeadShowHairOverride) EquipmentParameterFlag.HeadHideScalp


    // Gather the EQP flags across the worn equipment. Only actual gear carries an
    // EQP entry; character parts and placeholder items are skipped by type.
    let aggregateFlags (gearItems: IItemModel list) : Async<ActiveFlags> =
        async {
            let eqp = Eqp()
            let mutable allFlags : Map<EquipmentParameterFlag, bool> = Map.empty

            for item in gearItems do
                match item with
                | :? XivGear when item.ModelInfo.PrimaryID > 0 ->
                    try
                        let! entry = eqp.GetEqpEntry(item) |> Async.AwaitTask
                        if not (obj.ReferenceEquals(entry, null)) then
                            for flag in entry.GetFlags() do
                                allFlags <- allFlags.Add(flag.Key, flag.Value)
                    with ex ->
                        Log.Error("Could not read EQP entry for {Item}: {Message}", item.Name, ex.Message)
                | _ -> ()

            let used =
                allFlags
                |> Map.filter (fun flag value ->
                    let name = flag.ToString()
                    (name.Contains("Hide") && value) || (name.Contains("Show") && not value))
                |> resolveConflicts allFlags

            return { All = allFlags; Used = used }
        }


    // Slots whose models should not render at all under the active flags
    let hiddenSlots (flags: ActiveFlags) : Set<GearItemSlot> =
        let used = flags.Used
        let whenCleared flag slot = if isCleared used flag then Some slot else None
        let whenSet flag slot = if isSet used flag then Some slot else None

        [
            whenCleared EquipmentParameterFlag.BodyShowLeg GearItemSlot.Legs
            whenCleared EquipmentParameterFlag.BodyShowHand GearItemSlot.Hand
            whenCleared EquipmentParameterFlag.BodyShowHead GearItemSlot.Head
            whenCleared EquipmentParameterFlag.LegShowFoot GearItemSlot.Feet
            whenSet EquipmentParameterFlag.HeadHideHair GearItemSlot.Hair
            whenCleared EquipmentParameterFlag.HeadShowEarViera GearItemSlot.Ear
            whenCleared EquipmentParameterFlag.LegShowTail GearItemSlot.Tail
            whenCleared EquipmentParameterFlag.BodyShowTail GearItemSlot.Tail

            // Accessories are tracked for the day accessory rendering lands
            whenCleared EquipmentParameterFlag.HeadShowNecklace GearItemSlot.Neck
            whenCleared EquipmentParameterFlag.BodyShowNecklace GearItemSlot.Neck
            whenCleared EquipmentParameterFlag.HandShowBracelet GearItemSlot.Wrists
            whenCleared EquipmentParameterFlag.BodyShowBracelet GearItemSlot.Wrists
            whenCleared EquipmentParameterFlag.HandShowRingL GearItemSlot.FingerL
            whenCleared EquipmentParameterFlag.HandShowRingR GearItemSlot.FingerR
            whenCleared EquipmentParameterFlag.HeadShowEarrings GearItemSlot.Ears
        ]
        |> List.choose id
        |> Set.ofList


    // Removals are counted and reported. Part hiding that quietly does nothing
    // looks exactly like part hiding that works on a model with no such part,
    // and there is no way to tell them apart from the render.
    let mutable private removalLog : (string * int) list = []

    let private removeParts (model: TTModel) (attribute: string) =
        let mutable removed = 0
        for group in model.MeshGroups do
            let kept =
                group.Parts
                |> Seq.filter (fun part -> not (part.Attributes.Contains(attribute)))
                |> List.ofSeq
            removed <- removed + (group.Parts.Count - List.length kept)
            group.Parts <- List<TTMeshPart>(kept)
        removalLog <- (attribute, removed) :: removalLog


    /// The letter-suffixed attributes are the IMC entry's part mask: bit 0 is
    /// `_a`, bit 1 `_b`, and so on to `_j`. The prefix names the slot -- `atr_tv_a`
    /// on a top, `atr_dv_a` on legs -- so the match is on the shape, not a list.
    ///
    /// This is the whole difference between two items that share a model.
    /// Alexandrian Coat of Casting is mask 0x03F2 and of Scouting is 0x03FD on
    /// model e0401: one draws a 684-vertex part the other hides, and the other
    /// three parts the reverse. Drawing both at once is drawing two coats.
    let private variantAttribute = Regex(@"^atr_[a-z]{2}_([a-j])$")

    let applyVariantMask (mask: uint16) (model: TTModel) : TTModel =
        let hiddenByMask (part: TTMeshPart) =
            part.Attributes
            |> Seq.exists (fun attr ->
                let m = variantAttribute.Match attr
                if not m.Success then false
                else
                    let bit = int m.Groups.[1].Value.[0] - int 'a'
                    mask &&& (1us <<< bit) = 0us)

        let mutable removed = 0
        for group in model.MeshGroups do
            let kept = group.Parts |> Seq.filter (fun part -> not (hiddenByMask part)) |> List.ofSeq
            removed <- removed + (group.Parts.Count - List.length kept)
            group.Parts <- List<TTMeshPart>(kept)

        if removed > 0 then
            Log.Debug("IMC mask 0x{Mask:X4} hid {Count} mesh part(s)", mask, removed)

        model.MeshGroups <-
            model.MeshGroups
            |> Seq.filter (fun group -> group.Parts.Count > 0)
            |> fun groups -> List<TTMeshGroup>(groups)
        model


    let private applyShape (model: TTModel) (shape: string) =
        ModelModifiers.ApplyShapes(model, List<string>([ shape ]), false)


    // ------------------------------------------------------------------
    // Which model a flag acts on, and what it does to it.
    //
    // An equipment parameter belongs to the piece that SETS it but acts on a
    // DIFFERENT piece: a boot says how far up the leg it reaches, and the thing
    // that has to get out of its way is the trousers. So every rule below names
    // the slot it trims, and a rule whose slot is not the one being built does
    // nothing.
    //
    // Applying every flag to every model -- which is what happens when the
    // flags are one merged set and the model is whatever is in hand -- deletes
    // parts off pieces the flag was never about. That is the likeliest cause of
    // gear going partly invisible when an unrelated slot changes.
    //
    // The directions are not reasoned, they are measured. Censusing which
    // slot's models actually carry each attribute and shape key across 300
    // equipment ids gives (probe: `attributes`):
    //
    //   atr_hij  atr_ude  atr_nek           top only
    //   atr_kod  atr_hiz  atr_sne           legs only
    //   atr_leg                             feet only
    //   atr_inr                             head only
    //   atr_lpd                             legs and feet
    //   atr_lod                             every slot
    //   shp_hij  shp_ude  shp_kat  shp_nek  top only
    //   shp_hiz  shp_sne  shp_mom  shp_kos  legs only
    //   shp_arm                             gloves only
    //   shp_leg                             feet only
    //
    // Two names the old rules used do not exist in any equipment model at all:
    // `atr_arm`, which three branches tried to remove, and `shp_kod`, which the
    // waist rule tried to apply -- the waist shape is `shp_kos`. Both were
    // silently doing nothing.
    // ------------------------------------------------------------------

    // A limb is a chain of segments, and a covering piece names how far along it
    // reaches. Everything OUTBOARD of that boundary comes off, and the shape at
    // the boundary closes the seam. Attribute and shape share a name, which is
    // what makes the pairing checkable rather than a matter of taste.
    //
    // Arm, inboard to outboard:  kat (shoulder)  hij (elbow)  ude (forearm)
    // Leg, inboard to outboard:  mom (thigh)     hiz (knee)   sne (shin)
    //
    // The EQP bits only distinguish two covered lengths per limb -- the
    // framework's own note says HandHideElbow "requires bit 26 on as well",
    // and FootHideKnee likewise requires FootHideCalf -- so `shp_kat` and
    // `shp_mom` have no flag combination that reaches them. They are left
    // unclaimed rather than assigned to a length by guesswork.
    let applyMeshFlags
            (flags: ActiveFlags)
            (hasTail: bool)
            (slot: GearItemSlot)
            (model: TTModel) : TTModel =
        removalLog <- []

        let isUsed flag = flags.Used |> Map.containsKey flag

        /// Trim and reshape, but only when this is the model the rule is about.
        let rule (target: GearItemSlot) (attributes: string list) (shape: string option) =
            if slot = target then
                for attribute in attributes do removeParts model attribute
                shape |> Option.iter (applyShape model)

        // `atr_lod` is NOT removed here, and the name is why it briefly was.
        // Reading it as a level-of-detail duplicate and dropping it took real
        // geometry off every model -- 226 vertices from one coat alone. Whatever
        // it selects, it is not something this renderer can discard on the
        // strength of three letters. Left alone until there is evidence.

        // The tail cutout, which no equipment parameter governs: the same model
        // serves every race, and SmallClothes Legs and Emperor's New Breeches
        // are identical in both material set and part mask, so nothing in the
        // item can be deciding it. It depends on the WEARER.
        //
        // `atr_tlh` is not touched. It sits alongside `atr_tls` in the census at
        // similar counts and reads like its opposite, but "reads like" is what
        // put a hole in the last build.
        if not hasTail then removeParts model "atr_tls"

        // --- Gloves reaching up the arm: the TOP gets out of the way ---
        let handCoversForearm = isUsed EquipmentParameterFlag.HandHideForearm
        let handCoversElbow = handCoversForearm && isUsed EquipmentParameterFlag.HandHideElbow
        if handCoversElbow then rule GearItemSlot.Body [ "atr_ude"; "atr_hij" ] (Some "shp_hij")
        elif handCoversForearm then rule GearItemSlot.Body [ "atr_ude" ] (Some "shp_ude")

        // --- Boots reaching up the leg: the LEGS get out of the way ---
        let footCoversCalf = isUsed EquipmentParameterFlag.FootHideCalf
        let footCoversKnee = footCoversCalf && isUsed EquipmentParameterFlag.FootHideKnee
        if footCoversKnee then rule GearItemSlot.Legs [ "atr_sne"; "atr_hiz" ] (Some "shp_hiz")
        elif footCoversCalf then rule GearItemSlot.Legs [ "atr_sne" ] (Some "shp_sne")

        // --- A top covering the waist: the LEGS lose their waistband ---
        if isUsed EquipmentParameterFlag.BodyHideWaist then
            rule GearItemSlot.Legs [ "atr_kod" ] (Some "shp_kos")

        // --- A top covering the glove: the GLOVE loses its arm ---
        // The three length flags all mean the same thing here, and the glove
        // carries one shape for it rather than one per length.
        if isUsed EquipmentParameterFlag.BodyHideShortGloves
           || isUsed EquipmentParameterFlag.BodyHideMidGloves
           || isUsed EquipmentParameterFlag.BodyHideLongGloves then
            rule GearItemSlot.Hand [] (Some "shp_arm")

        // --- A top covering the gorget: the HEAD loses its collar ---
        if isUsed EquipmentParameterFlag.BodyHideGorget then
            rule GearItemSlot.Head [ "atr_inr" ] None

        // --- Trousers covering the boot ---
        if isUsed EquipmentParameterFlag.LegHideKneePads then
            rule GearItemSlot.Feet [ "atr_lpd" ] None
        if isUsed EquipmentParameterFlag.LegHideShortBoot
           || isUsed EquipmentParameterFlag.LegHideHalfBoot then
            rule GearItemSlot.Feet [ "atr_leg" ] (Some "shp_leg")

        // --- Headgear covering the neck: the TOP loses its collar ---
        if isUsed EquipmentParameterFlag.HeadHideNeck then
            rule GearItemSlot.Body [ "atr_nek"; "atr_nek2" ] (Some "shp_nek")

        // Groups that lost every part have nothing left to draw
        model.MeshGroups <-
            model.MeshGroups
            |> Seq.filter (fun group -> group.Parts.Count > 0)
            |> fun groups -> List<TTMeshGroup>(groups)

        // What the flags actually did, which is the only way to tell trimming
        // that found nothing from trimming that never ran.
        let acted = removalLog |> List.filter (fun (_, n) -> n > 0)
        Log.Debug(
            "{Slot}: {FlagCount} active equipment parameter(s); mesh parts removed: {Removed}",
            slot, flags.Used.Count,
            (if List.isEmpty acted then "none"
             else acted |> List.map (fun (a, n) -> sprintf "%s x%d" a n) |> String.concat ", "))

        model
