namespace Hydaelyn_Clothiers.Services.Models

open System.Collections.Generic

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

    type GloveStyle = ShortGlove | MidGlove | LongGlove | NoGlove
    type BootStyle = Shoe | MidBoot | LongBoot | NoBoot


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


    // The hand item's own hide flags classify its glove length
    let private gloveStyle (allFlags: Map<EquipmentParameterFlag, bool>) : GloveStyle =
        match isSet allFlags EquipmentParameterFlag.HandHideElbow, isSet allFlags EquipmentParameterFlag.HandHideForearm with
        | true, false   -> ShortGlove
        | false, true   -> MidGlove
        | true, true    -> LongGlove
        | false, false  -> NoGlove


    let private bootStyle (allFlags: Map<EquipmentParameterFlag, bool>) : BootStyle =
        match isSet allFlags EquipmentParameterFlag.FootHideKnee, isSet allFlags EquipmentParameterFlag.FootHideCalf with
        | true, false   -> Shoe
        | false, true   -> MidBoot
        | true, true    -> LongBoot
        | false, false  -> NoBoot


    // Some flags override each other, eg a body that hides long gloves cancels the
    // glove's own arm-hiding so skin does not disappear beneath a removed sleeve
    let private resolveConflicts (allFlags: Map<EquipmentParameterFlag, bool>) (used: Map<EquipmentParameterFlag, bool>) =
        let glove = gloveStyle allFlags
        let boot = bootStyle allFlags
        let removeIf condition flag (flags: Map<EquipmentParameterFlag, bool>) =
            if condition then flags |> Map.remove flag else flags

        used
        |> removeIf (isSet allFlags EquipmentParameterFlag.BodyHideLongGloves && glove = LongGlove) EquipmentParameterFlag.HandHideElbow
        |> removeIf (isSet allFlags EquipmentParameterFlag.BodyHideLongGloves && glove = LongGlove) EquipmentParameterFlag.HandHideForearm
        |> removeIf (isSet allFlags EquipmentParameterFlag.BodyHideMidGloves && glove = MidGlove) EquipmentParameterFlag.HandHideForearm
        |> removeIf (isSet allFlags EquipmentParameterFlag.BodyHideShortGloves && glove = ShortGlove) EquipmentParameterFlag.HandHideElbow
        |> removeIf (isCleared allFlags EquipmentParameterFlag.BodyShowHand) EquipmentParameterFlag.HandHideElbow
        |> removeIf (isCleared allFlags EquipmentParameterFlag.BodyShowHand) EquipmentParameterFlag.HandHideForearm
        |> removeIf (isSet allFlags EquipmentParameterFlag.LegHideHalfBoot) EquipmentParameterFlag.FootHideKnee
        |> removeIf (isSet allFlags EquipmentParameterFlag.LegHideShortBoot) EquipmentParameterFlag.FootHideAnkle
        |> removeIf (isSet allFlags EquipmentParameterFlag.LegHideShortBoot) EquipmentParameterFlag.FootHideKnee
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


    let private removeParts (model: TTModel) (attribute: string) =
        for group in model.MeshGroups do
            group.Parts <-
                group.Parts
                |> Seq.filter (fun part -> not (part.Attributes.Contains(attribute)))
                |> fun parts -> List<TTMeshPart>(parts)


    let private applyShape (model: TTModel) (shape: string) =
        ModelModifiers.ApplyShapes(model, List<string>([ shape ]), false)


    // Trim hidden mesh parts and apply their replacement shapes on a loaded model.
    // The shape keys and attributes are the game's own identifiers for each region.
    let applyMeshFlags (flags: ActiveFlags) (model: TTModel) : TTModel =
        let glove = gloveStyle flags.All
        let boot = bootStyle flags.All

        for flag in flags.Used do
            match flag.Key, flag.Value with
            | EquipmentParameterFlag.BodyHideWaist, true ->
                applyShape model "shp_kod"
                removeParts model "atr_kod"
            | EquipmentParameterFlag.BodyHideLongGloves, true when glove = LongGlove ->
                applyShape model "shp_arm"
                removeParts model "atr_arm"
            | EquipmentParameterFlag.BodyHideMidGloves, true when glove = MidGlove ->
                applyShape model "shp_arm"
                removeParts model "atr_arm"
            | EquipmentParameterFlag.BodyHideShortGloves, true when glove = ShortGlove ->
                removeParts model "atr_arm"
            | EquipmentParameterFlag.BodyHideGorget, true ->
                applyShape model "shp_inr"
                removeParts model "atr_inr"
            | EquipmentParameterFlag.LegHideKneePads, true ->
                applyShape model "shp_lpd"
                removeParts model "atr_lpd"
            | EquipmentParameterFlag.LegHideShortBoot, true when boot = Shoe ->
                applyShape model "shp_leg"
                removeParts model "atr_leg"
            | EquipmentParameterFlag.LegHideHalfBoot, true when boot = MidBoot ->
                applyShape model "shp_leg"
                removeParts model "atr_leg"
            | EquipmentParameterFlag.HandHideElbow, true ->
                match glove with
                | ShortGlove -> applyShape model "shp_hij"
                | MidGlove -> applyShape model "shp_ude"
                | LongGlove ->
                    applyShape model "shp_kat"
                    removeParts model "atr_ude"
                | NoGlove -> ()
            | EquipmentParameterFlag.HandHideForearm, true ->
                match glove with
                | ShortGlove -> applyShape model "shp_hij"
                | MidGlove ->
                    applyShape model "shp_ude"
                    removeParts model "atr_hij"
                | LongGlove ->
                    applyShape model "shp_kat"
                    removeParts model "atr_hij"
                | NoGlove -> ()
            | EquipmentParameterFlag.FootHideKnee, true ->
                match boot with
                | Shoe -> applyShape model "shp_sne"
                | MidBoot ->
                    applyShape model "shp_hiz"
                    removeParts model "atr_hiz"
                | LongBoot ->
                    applyShape model "shp_mom"
                    removeParts model "atr_hiz"
                | NoBoot -> ()
            | EquipmentParameterFlag.FootHideCalf, true ->
                match boot with
                | Shoe -> applyShape model "shp_sne"
                | MidBoot ->
                    applyShape model "shp_hiz"
                    removeParts model "atr_sne"
                | LongBoot ->
                    applyShape model "shp_mom"
                    removeParts model "atr_sne"
                | NoBoot -> ()
            | EquipmentParameterFlag.HeadHideScalp, true ->
                applyShape model "shp_hib"
                removeParts model "atr_kam"
            | EquipmentParameterFlag.HeadHideNeck, true ->
                applyShape model "shp_nek"
                removeParts model "atr_nek"
            | EquipmentParameterFlag.HeadShowEarAura, false ->
                applyShape model "shp_hrn"
                removeParts model "atr_hrn"
            | EquipmentParameterFlag.HeadShowEarHuman, false ->
                removeParts model "atr_mim"
            | EquipmentParameterFlag.HeadShowEarMiqo, false ->
                applyShape model "shp_top"
                removeParts model "atr_top"
            | _ -> ()

        // Groups that lost every part have nothing left to draw
        model.MeshGroups <-
            model.MeshGroups
            |> Seq.filter (fun group -> group.Parts.Count > 0)
            |> fun groups -> List<TTMeshGroup>(groups)

        model
