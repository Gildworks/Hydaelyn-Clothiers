namespace Hydaelyn_Clothiers.Services.Models

open System.Collections.Generic
open System.Text.RegularExpressions

open GearItemService
open Hydaelyn_Clothiers.Services.EquipSlot

open Serilog

open xivModdingFramework.General.Enums
open xivModdingFramework.Items.Categories
open xivModdingFramework.Items.DataContainers
open xivModdingFramework.Items.Interfaces
open xivModdingFramework.Models.DataContainers
open xivModdingFramework.Models.FileTypes
open xivModdingFramework.Models.Helpers


// Interprets the EQP (equipment parameter) flags of everything worn to decide what
// stays visible: helmets hide hair, robes hide leg gear, long gloves hide forearms,
// and so on. Slot-level results hide whole models; mesh-level results trim parts.
module VisibilityFlags =

    type ActiveFlags = { Eqp : uint64 }
    let private defaultEqp = 0x003FE00070603F00UL
    let empty : ActiveFlags = { Eqp = defaultEqp }
    
    let private byteOf (eqp: uint64) (index: int) : int =
        int ((eqp >>> (8 * index)) &&& 0xFFUL)
    
    let private withByte (index: int) (value: int) (eqp: uint64) : uint64 =
        (eqp &&& ~~~(0xFFUL <<< (8 * index))) ||| (uint64 (value &&& 0xFF) <<< (8 * index))
        
    let private has (eqp: uint64) (flag: EquipmentParameterFlag) : bool =
        (eqp >>> int flag) &&& 1UL = 1UL
        
    let private slotCode (slot: GearItemSlot) : string option =
        match slot with
        | GearItemSlot.Head -> Some "met"
        | GearItemSlot.Body -> Some "top"
        | GearItemSlot.Hand -> Some "glv"
        | GearItemSlot.Legs -> Some "dwn"
        | GearItemSlot.Feet -> Some "sho"
        | _ -> None
        
    let private entryBits (eqp: Eqp) (setId: int) (code: string) : Async<uint64 option> =
        async {
            if setId <= 0 then return None else
            try
                let! entry = eqp.GetEqpEntry(setId, code) |> Async.AwaitTask
                if obj.ReferenceEquals(entry, null) then return None
                else
                    let mutable bits = 0UL
                    for flag in entry.GetFlags() do
                        if flag.Value then bits <- bits ||| (1UL <<< int flag.Key)
                    return Some bits
            with ex ->
                Log.Error("Could not read the {Slot} eqp of set {Set}: {Message}", code, setId, ex.Message)
                return None
        }
        
    let private reachCode (slotByte: int) : int = (slotByte >>> 1) &&& 3
    
    let private substituteByReach (eqp: uint64) : uint64 =
        let body = byteOf eqp 0
        let body' =
            match reachCode (byteOf eqp 3) with
            | 2 -> (body &&& ~~~0x18) ||| (if body &&& 0x20 <> 0 then 0x10 else 0)
            | 3 -> (body &&& ~~~0x18) ||| (if body &&& 0x40 <> 0 then 0x10 else 0)
            | _ -> body
        let legs = byteOf eqp 2
        let legs' =
            match reachCode (byteOf eqp 4) with
            | 2 -> (legs &&& ~~~0x0C) ||| (if legs &&& 0x10 <> 0 then 0x08 else 0)
            | 3 -> legs &&& ~~~0x0C
            | _ -> legs
        eqp |> withByte 0 body' |> withByte 2 legs'
        
        
    let aggregateFlags (worn: (GearItemSlot * IItemModel) list) : Async<ActiveFlags> =
        async {
            let eqp = Eqp()
            let setOf (slot: GearItemSlot) : int =
                worn
                |> List.tryPick (fun (s, item) ->
                    match item with
                    | :? XivGear when s = slot && item.ModelInfo.PrimaryID > 0 -> Some item.ModelInfo.PrimaryID
                    | _ -> None
                )
                |> Option.defaultValue 0
                
            let topSet = setOf GearItemSlot.Body
            let! top = entryBits eqp topSet "top"
            let topClears (flag: EquipmentParameterFlag) =
                match top with
                | Some bits -> not (has bits flag)
                | None -> false
            
            let headSet = if topClears EquipmentParameterFlag.BodyShowHead then topSet else setOf GearItemSlot.Head
            let handSet = if topClears EquipmentParameterFlag.BodyShowHand then topSet else setOf GearItemSlot.Hand
            let legSet = if topClears EquipmentParameterFlag.BodyShowLeg then topSet else setOf GearItemSlot.Legs
            
            let! head = entryBits eqp headSet "met"
            let! hand = entryBits eqp handSet "glv"
            let! legs = entryBits eqp legSet "dwn"
            
            let footSet =
                match legs with
                | Some bits when not (has bits EquipmentParameterFlag.LegShowFoot) -> legSet
                | _ -> setOf GearItemSlot.Feet
            let! feet = entryBits eqp footSet "sho"
            
            let place (mask: uint64) (entry: uint64 option) (into: uint64) =
                match entry with
                | Some bits -> (into &&& ~~~mask) ||| (bits &&& mask)
                | None -> into
                
            let gathered =
                defaultEqp
                |> place 0x000000000000FFFFUL top
                |> place 0x0000000000FF0000UL legs
                |> place 0x00000000FF000000UL hand
                |> place 0x000000FF00000000UL feet
                |> place 0xFFFFFF0000000000UL head
                
            return { Eqp = substituteByReach gathered }
        }
        
    let private earKind (race: XivBaseRace) : int =
        match race with
        | XivBaseRace.Elezen | XivBaseRace.Lalafell -> 1
        | XivBaseRace.Miqote -> 2
        | XivBaseRace.AuRa -> 3
        | XivBaseRace.Viera -> 4
        | XivBaseRace.Hrothgar -> 5
        | _ -> 0
        
    let private earringsHidden (eqp: uint64) (wearer: XivBaseRace) : bool =
        let bit (n: int) = (eqp >>> n) &&& 1UL = 1UL
        let hairCode = (byteOf eqp 5 >>> 1) &&& 7
        match earKind wearer with
        | 0 -> not (bit 46)
        | 1 -> not (bit 47)
        | 2 -> not (bit 48)
        | 3 -> not (bit 49)
        | 4 -> not (bit 48 || hairCode = 5)
        | 5 -> hairCode = 1 || hairCode = 6 || not (bit 48 || hairCode = 5)
        | _ -> false
        
    let hiddenSlots (flags: ActiveFlags) (wearer: XivBaseRace) : Set<GearItemSlot> =
        let eqp = flags.Eqp
        let on = has eqp
        let body = on EquipmentParameterFlag.EnableBodyFlags
        let legs = on EquipmentParameterFlag.EnableLegFlags
        let hand = on EquipmentParameterFlag.EnableHandFlags
        let head = on EquipmentParameterFlag.EnableHeadFlags
        let when' condition slot = if condition then Some slot else None
        
        [
            when' (body && not (on EquipmentParameterFlag.BodyShowHead)) GearItemSlot.Head
            when' (body && not (on EquipmentParameterFlag.BodyShowHand)) GearItemSlot.Hand
            when' (body && not (on EquipmentParameterFlag.BodyShowLeg)) GearItemSlot.Legs
            when' (legs && not (on EquipmentParameterFlag.LegShowFoot)) GearItemSlot.Feet
            
            when' (body && not (on EquipmentParameterFlag.BodyShowTail)) GearItemSlot.Tail
            when' (legs && not (on EquipmentParameterFlag.LegShowTail)) GearItemSlot.Tail
            
            when' (head && not (on EquipmentParameterFlag.Bit59) && not (on EquipmentParameterFlag.HeadShowEarViera)) GearItemSlot.Ear
            
            when' (head && earringsHidden eqp wearer) GearItemSlot.Ears
            
            when' (body && not (on EquipmentParameterFlag.BodyShowNecklace)) GearItemSlot.Neck
            when' (head && not (on EquipmentParameterFlag.HeadShowNecklace)) GearItemSlot.Neck
            when' (body && not (on EquipmentParameterFlag.BodyShowBracelet)) GearItemSlot.Wrists
            when' (hand && not (on EquipmentParameterFlag.HandShowBracelet)) GearItemSlot.Wrists
            when' (hand && not (on EquipmentParameterFlag.HandShowRingL)) GearItemSlot.FingerL
            when' (hand && not (on EquipmentParameterFlag.HandShowRingR)) GearItemSlot.FingerR
        ]
        |> List.choose id
        |> Set.ofList
        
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
        
    let private removeAll (model: TTModel) (label: string) =
        let mutable removed = 0
        for group in model.MeshGroups do
            removed <- removed + group.Parts.Count
            group.Parts <- List<TTMeshPart>()
        removalLog <- (label, removed) :: removalLog
        
    let private variantAttribute = Regex(@"^atr_[a-z]{2}_([a-j])$")
    
    let applyVariantMask (mask: uint16) (model: TTModel) : TTModel =
        let hiddenByMask (part: TTMeshPart) =
            part.Attributes
            |> Seq.exists (fun attr ->
                let m = variantAttribute.Match attr
                if not m.Success then false
                else
                    let bit = int m.Groups[1].Value[0] - int 'a'
                    mask &&& (1us <<< bit) = 0us
            )
        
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
        
    let applyMeshFlags (flags: ActiveFlags) (wearer: XivBaseRace) (slot: GearItemSlot) (model: TTModel) : TTModel =
        removalLog <- []
        
        let eqp = flags.Eqp
        let on = has eqp
        let hide = removeParts model
        let shape = applyShape model
        
        let body = byteOf eqp 0
        let legs = byteOf eqp 2
        let hand = byteOf eqp 3
        let feet = byteOf eqp 4
        let head = byteOf eqp 5
        
        let bodyEnabled = on EquipmentParameterFlag.EnableBodyFlags
        let legEnabled = on EquipmentParameterFlag.EnableLegFlags
        let handEnabled = on EquipmentParameterFlag.EnableHandFlags
        let footEnabled = on EquipmentParameterFlag.EnableFootFlags
        let headEnabled = on EquipmentParameterFlag.EnableHeadFlags
        
        let tailPatch () =
            match wearer with
            | XivBaseRace.Miqote | XivBaseRace.AuRa | XivBaseRace.Hrothgar -> hide "atr_tlh"
            | _ -> hide "atr_tls"
            
        let sleeveCoversGlove = (body &&& 0x18) > (hand &&& 0x08)
        let legCoversBoot = (legs &&& 0x0C) > ((feet >>> 1) &&& 0x04)
        let robe = bodyEnabled && (body &&& 0x06) = 0x04
        let trimForBoots () =
            if footEnabled && not legCoversBoot then
                match reachCode feet with
                | 1 -> shape "shp_sne"
                | 2 ->
                    hide "atr_sne"
                    shape "shp_hiz"
                | 3 ->
                    hide "atr_sne"
                    hide "atr_hiz"
                    shape "shp_mom"
                | _ -> ()
        
        let trimEars () =
            match earKind wearer with
            | 0 | 1 -> if not (on EquipmentParameterFlag.HeadShowEarHuman) then hide "atr_mim"
            | 2 -> if not (on EquipmentParameterFlag.HeadShowEarMiqo) then hide "atr_top"
            | 3 -> if not (on EquipmentParameterFlag.HeadShowEarAura) then hide "atr_hrn"
            | 5 ->
                match head &&& 0x0E with
                | 0 -> if not (on EquipmentParameterFlag.HeadShowEarMiqo) then hide "atr_top"
                | 0x0A -> ()
                | _ -> hide "atr_top"
            | _ -> ()
            
        let hairCode = (head >>> 1) &&& 7
        
        match slot with
        | GearItemSlot.Head ->
            if bodyEnabled && on EquipmentParameterFlag.BodyHideGorget then hide "atr_inr"
        | GearItemSlot.Body ->
            tailPatch ()
            if headEnabled && on EquipmentParameterFlag.HeadHideNeck && not (on EquipmentParameterFlag.BodyHideGorget) then
                hide "atr_nek"
                shape "shp_nek"
            if handEnabled && not sleeveCoversGlove then
                match reachCode hand with
                | 1 -> shape "shp_hij"
                | 2 ->
                    hide "atr_hij"
                    shape "shp_ude"
                | 3 ->
                    hide "atr_hij"
                    hide "atr_ude"
                    shape "shp_kat"
                | _ -> ()
            trimForBoots ()
        | GearItemSlot.Hand ->
            if bodyEnabled && sleeveCoversGlove then
                hide "atr_arm"
                shape "shp_arm"
        | GearItemSlot.Legs ->
            tailPatch ()
            if bodyEnabled && (body &&& 0X06) <> 0 then
                hide "atr_kod"
                shape "shp_kos"
            trimForBoots ()
            if robe then
                hide "atr_lpd"
                shape "shp_sho"
        | GearItemSlot.Feet ->
            let mutable keepsPad = not robe
            let mutable keepsShaft = not robe
            if legEnabled then
                keepsShaft <- keepsPad && not (on EquipmentParameterFlag.LegHideKneePads)
                keepsPad <- keepsShaft
                if legCoversBoot then
                    hide "atr_leg"
                    shape "shp_leg"
                    keepsPad <- false
                if not keepsPad then hide "atr_lpd"
                if not keepsShaft then shape "shp_sho"
        | GearItemSlot.Hair ->
            if headEnabled then
                let miqote = earKind wearer = 2
                match hairCode with
                | 1 ->
                    hide "atr_kam"
                    shape "shp_hib"
                | 2 | 4 ->
                    if miqote then
                        hide "atr_kam"
                        hide "atr_sta"
                    else
                        removeAll model "hair"
                | 3 ->
                    removeAll model "hair"
                | 5 ->
                    match wearer with
                    | XivBaseRace.Hrothgar | XivBaseRace.Viera -> ()
                    | _ ->
                        hide "atr_kam"
                        shape "shp_hib"
                | 6 ->
                    shape "shp_hib"
                    hide "atr_kam"
                    hide "atr_bak"
                | _ -> ()
                trimEars ()
        | GearItemSlot.Face ->
            if headEnabled then
                match hairCode with
                | 3 ->
                    if earKind wearer = 3 then
                        hide "atr_kao"
                        if not (on EquipmentParameterFlag.HeadShowEarAura) then hide "atr_hrn"
                    else
                        removeAll model "face"
                | 4 ->
                    hide "atr_hig"
                    trimEars ()
                | _ -> trimEars ()
        | _ -> ()
        
        model.MeshGroups <-
            model.MeshGroups
            |> Seq.filter (fun group -> group.Parts.Count > 0)
            |> fun groups -> List<TTMeshGroup>(groups)
            
        let acted = removalLog |> List.filter (fun (_, n) -> n > 0)
        Log.Debug(
            "{Slot}: equipment parameter {Eqp:X16}; mesh parts removed: {Removed}",
            slot, eqp,
            (if List.isEmpty acted then "none"
             else acted |> List.map (fun (a, n) -> sprintf "%s x%d" a n) |> String.concat ", "))
        model