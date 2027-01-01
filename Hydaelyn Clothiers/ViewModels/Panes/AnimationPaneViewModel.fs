namespace Hydaelyn_Clothiers.ViewModels

open Avalonia.Media
open Avalonia.Media.Imaging
open Avalonia.Threading

open Constants

open Hydaelyn_Clothiers.Services.Animation
open Hydaelyn_Clothiers.Services.Animation.AnimationSets
open Hydaelyn_Clothiers.Services.Animation.AnimationState
open Hydaelyn_Clothiers.Services.Animation.Emotes
open Hydaelyn_Clothiers.Services.EquipSlot
open Hydaelyn_Clothiers.Services.Render

open System
open System.Collections.ObjectModel
open System.Threading.Tasks
open System.Windows.Input

type AnimationChoice(key: string, name: string, command: string, icon: int, swatch: IBrush, order: int, selection: Selection) =
    inherit FaceOption()
    
    let mutable isCurrent : bool = false
    let mutable isAvailable : bool = true
    
    member _.Key : string = key
    member _.Name : string = name
    member _.Order : int = order
    member _.HasIcon : bool = icon > 0
    member _.Icon : Task<Bitmap | null> = if icon > 0 then  GearIconService.getIcon icon else Task.FromResult(null)
    member _.Swatch : IBrush = swatch
    member _.Selection : Selection = selection
    
    member _.Tip : string =
        if not isAvailable then $"{name}\nNot available with this weapon selection."
        elif command = String.Empty then name
        else $"{name}\n{command}"
        
    member this.IsCurrent
        with get () = isCurrent
        and set (v: bool) =
            if v <> isCurrent then
                isCurrent <- v
                this.Notify "IsCurrent"
                
    member this.IsAvailable
        with get () = isAvailable
        and set (v: bool) =
            if v <> isAvailable then
                isAvailable <- v
                this.Notify "IsAvailable"
                this.Notify "Tip"
                
    member _.IsFavorite : bool = Favorites.animations.Contains key
    member _.FavoriteCommand : ICommand = SimpleCommand(fun _ -> Favorites.animations.Toggle key)
    
    member this.FavoriteTip : string =
        if this.IsFavorite then
            "Remove favorite"
        else
            "Add to favorites"
            
    member this.RefreshFavorite() : unit =
        for name in [
            "IsFavorite"
            "FavoriteTip"
        ] do
            this.Notify name
            
            
type AnimationPage(name: string, choices: AnimationChoice seq, hint: string) =
    inherit PaneTab(name)
    
    let choices : ObservableCollection<AnimationChoice> = ObservableCollection<AnimationChoice>(choices)
    
    member _.Choices : ObservableCollection<AnimationChoice> = choices
    member _.Hint : string = hint
    member _.IsEmpty : bool = choices.Count = 0
    
    member this.Replace (next: AnimationChoice seq) : unit =
        choices.Clear()
        for choice in next do choices.Add choice
        this.Notify "IsEmpty"
        
    member this.Sort (byName: bool) : unit =
        let sorted =
            if byName then choices |> Seq.sortWith (fun a b -> String.Compare(a.Name, b.Name, StringComparison.CurrentCulture)) |> List.ofSeq
            else choices |> Seq.sortBy _.Order |> List.ofSeq
        this.Replace sorted
        
        
type AnimationPaneViewModel() as this =
    inherit ViewModelBase()
    
    let swatch (color: string) : IBrush = SolidColorBrush(Color.Parse color)
    let idle : AnimationChoice = AnimationChoice("idle", "Idle", String.Empty, 0, swatch "#5B8C6E", 0, Idle)
    let battle : AnimationChoice = AnimationChoice("battle", "Battle Stance", String.Empty, 0, swatch "#A5503F", 1, BattleStance)
    
    let favorites : AnimationPage =
        AnimationPage(
            "Favorites",
            [],
            "No favorites yet, start adding some!"
        )
        
    let pages : ObservableCollection<AnimationPage> = ObservableCollection<AnimationPage>(
        [
            favorites
            AnimationPage("System", [ idle; battle ], String.Empty)
        ]
    )
    
    let mutable page : AnimationPage = pages[1]
    let mutable emotes : Emote list = []
    let mutable current : AnimationChoice = idle
    let mutable heldAtStart : bool = false
    let mutable byName : bool = UiPreferences.get "animationSort" = Some "name"
    
    let sorted () : AnimationPage seq = pages |> Seq.skip 2
    
    let refreshFavorites () : unit =
        let all = pages |> Seq.skip 1 |> Seq.collect _.Choices |> List.ofSeq
        for choice in all do choice.RefreshFavorite()
        Favorites.animations.List()
        |> List.choose (fun key -> all |> List.tryFind (fun choice -> choice.Key = key))
        |> favorites.Replace
        
    do
        idle.IsCurrent <- true
        page.IsSelected <- true
        Favorites.animations.Changed.Add(fun () -> refreshFavorites ())
        
    let currentEmote () : Emote option =
        match selection with
        | EmoteSlot (id, _) -> emotes |> List.tryFind (fun e -> e.Id = id)
        | _ -> None
        
    let refreshSlots () : unit =
        for i in 0 .. 6 do
            this.RaisePropertyChanged($"TimelineEnabled{i}")
            this.RaisePropertyChanged($"TimelineSelected{i}")
            
    let select (selection: Selection) : unit =
        AnimationState.selection <- selection
        refreshSlots ()
        UIEvents.publish cAnimationSelectionChanged
        
    let refreshAvailable () : unit =
        let wearer = SceneBuilder.wearer ()
        let armed = emotes |> List.filter (fun e -> e.Timelines[e.OpeningSlot] |> Option.exists _.Armed)
        if not armed.IsEmpty then
            async {
                let can = armed |> List.map (fun e -> string e.Id, canPlay wearer e e.OpeningSlot) |> Map.ofList
                Dispatcher.UIThread.Post(fun () ->
                    for choice in pages |> Seq.skip 1 |> Seq.collect _.Choices do
                        can.TryFind choice.Key |> Option.iter (fun available -> choice.IsAvailable <- available)
                )
            }
            |> Async.Start
            
    let play (choice: AnimationChoice) : unit =
        if heldAtStart then
            heldAtStart <- false
            paused <- false
            this.RaisePropertyChanged("IsAnimationPaused")
        current.IsCurrent <- false
        current <- choice
        choice.IsCurrent <- true
        this.RaisePropertyChanged(nameof this.CurrentName)
        select choice.Selection
        
    let slotEnabled (slot: int) : bool =
        match currentEmote () with
        | Some e -> e.Timelines[slot].IsSome
        | _ -> false
        
    let slotSelected (slot: int) : bool =
        match selection with
        | EmoteSlot (_, s) -> s = slot
        | _ -> false
        
    do
        async {
            let! list = all ()
            Dispatcher.UIThread.Post(fun () ->
                emotes <- list
                let pageOf (e: Emote) = if e.Icon = 0 || e.Order = 0 || e.Page = String.Empty then "Other" else e.Page
                let listed, others = list |> List.partition (fun e -> pageOf e <> "Other")
                for page, onPage in (listed @ others) |> List.groupBy pageOf do
                    let choices =
                        onPage |> List.mapi (fun i e ->
                            AnimationChoice(string e.Id, e.Name, e.Command, e.Icon, swatch "#8A7B57", i, EmoteSlot (e.Id, e.OpeningSlot))
                        )
                    pages.Add(AnimationPage(page, choices, String.Empty))
                if byName then for page in sorted () do page.Sort true
                refreshAvailable ()
                refreshFavorites ()
                if not favorites.IsEmpty then this.SelectedPage <- favorites
                refreshSlots ()
            )
        }
        |> Async.Start
        
        let weaponEvents = [ GearItemSlot.MainHand; GearItemSlot.OffHand ] |> List.map SlotEvents.gearEvent
        UIEvents.Raised.Add(fun name ->
            if name = cCharacterChangedIdentity || List.contains name weaponEvents then refreshAvailable ()
        )
        
    member _.AnimationsAvailable : bool = AnimationBaking.available ()
    member _.Pages : ObservableCollection<AnimationPage> = pages
    member _.CurrentName : string = current.Name
    
    member this.SelectedPage
        with get () = page
        and set (v: AnimationPage) =
            if not (isNull (box v)) && not (obj.ReferenceEquals(v, page)) then
                page.IsSelected <- false
                page <- v
                page.IsSelected <- true
                this.RaisePropertyChanged(nameof this.SelectedPage)
                
    member _.PlayCommand : ICommand =
        SimpleCommand(fun param ->
            match param with
            | :? AnimationChoice as choice when obj.ReferenceEquals(choice, current) ->
                heldAtStart <- heldAtStart || not paused
                paused <- true
                this.RaisePropertyChanged("IsAnimationPaused")
                UIEvents.publish cAnimationRestart
            | :? AnimationChoice as choice -> play choice
            | _ -> ()
        )
        
    member _.StopCommand : ICommand =
        SimpleCommand(fun param ->
            match param with
            | :? AnimationChoice as choice when obj.ReferenceEquals(choice, current) && not (obj.ReferenceEquals(choice, idle)) -> play idle
            | _ -> ()
        )
        
    member _.RestartCommand : ICommand =
        SimpleCommand(fun _ ->
            UIEvents.publish cAnimationRestart
        )
        
    member this.Keep() : unit -> unit =
        let choice, selection, paused = current, selection, paused
        fun () ->
            if AnimationState.selection <> selection then
                play choice
                if AnimationState.selection <> selection then select selection
            if AnimationState.paused <> paused then
                this.IsAnimationPaused <- paused
                this.RaisePropertyChanged(nameof this.IsAnimationPaused)
                
    member _.SortByName : bool = byName
    member _.SortByOrder : bool = not byName
    
    member _.SortCommand : ICommand =
        SimpleCommand(fun param ->
            let next = string param = "name"
            if next <> byName then
                byName <- next
                UiPreferences.set "animationSort" (if byName then Some "name" else None)
                for page in sorted () do page.Sort byName
                this.RaisePropertyChanged(nameof this.SortByName)
                this.RaisePropertyChanged(nameof this.SortByOrder)
        )
        
    member _.AnimationsEnabled : bool = not disabled
    member _.AnimationsDisabled
        with get () = disabled
        and set (v: bool) =
            if v <> disabled then
                disabled <- v
                this.RaisePropertyChanged("AnimationsEnabled")
                UIEvents.publish cAnimationSelectionChanged
    
    member _.IsAnimationPaused
        with get () = paused
        and set (v: bool) =
            if v <> paused then
                heldAtStart <- false
                paused <- v
                UIEvents.publish cAnimationTransportChanged
                
    member _.SelectTimelineCommand : ICommand =
        SimpleCommand(fun param ->
            match param, currentEmote () with
            | :? string as text, Some e ->
                match Int32.TryParse text with
                | true, slot when slot >= 0 && slot < 7 && e.Timelines[slot].IsSome ->
                    select (EmoteSlot (e.Id, slot))
                | _ -> ()
            | _ -> ()
        )
        
    member _.FrameForwardCommand : ICommand =
        SimpleCommand(fun _ ->
            paused <- true
            this.RaisePropertyChanged("IsAnimationPaused")
            UIEvents.publish cAnimationStepForward
        )
        
    member _.FrameBackwardsCommand : ICommand =
        SimpleCommand(fun _ ->
            paused <- true
            this.RaisePropertyChanged("IsAnimationPaused")
            UIEvents.publish cAnimationStepBackwards
        )
        
    member _.TimelineEnabled0 : bool = slotEnabled 0
    member _.TimelineEnabled1 : bool = slotEnabled 1
    member _.TimelineEnabled2 : bool = slotEnabled 2
    member _.TimelineEnabled3 : bool = slotEnabled 3
    member _.TimelineEnabled4 : bool = slotEnabled 4
    member _.TimelineEnabled5 : bool = slotEnabled 5
    member _.TimelineEnabled6 : bool = slotEnabled 6
    
    member _.TimelineSelected0 : bool = slotSelected 0
    member _.TimelineSelected1 : bool = slotSelected 1
    member _.TimelineSelected2 : bool = slotSelected 2
    member _.TimelineSelected3 : bool = slotSelected 3
    member _.TimelineSelected4 : bool = slotSelected 4
    member _.TimelineSelected5 : bool = slotSelected 5
    member _.TimelineSelected6 : bool = slotSelected 6