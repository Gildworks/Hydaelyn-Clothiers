namespace Hydaelyn_Clothiers.ViewModels

open Hydaelyn_Clothiers.Services

open System.Timers

type FilterPaneViewModel(icons: IIconService, crafterLevels: Map<string, int>) as this =
    inherit ViewModelBase()
    
    let jobs : JobsViewModel = JobsViewModel(icons, crafterLevels)
    
    let mutable racialRestrictions : bool = false
    let mutable onlyCrafted : bool = false
    let mutable useProfile : bool = false
    let mutable characterLevel : int = 100
    let mutable maxItemLevel : int = 1
    let mutable itemLevelLimit : int option = None
    
    let changed : Event<unit> = Event<unit>()
    
    let debounce : Timer =
        let timer = new Timer(200.0)
        timer.AutoReset <- false
        timer
        
    let announce () : unit =
        this.RaisePropertyChanged(nameof this.ActiveFilterCount)
        this.RaisePropertyChanged(nameof this.ActiveFilterLabel)
        changed.Trigger()
        
    do
        debounce.Elapsed.Add(fun _ -> Avalonia.Threading.Dispatcher.UIThread.Post(fun () -> announce ()))
        jobs.SelectionChanged.Add(fun () -> this.Schedule())
        
    member _.Changed : IEvent<unit> = changed.Publish
    
    member _.Schedule() : unit=
        debounce.Stop()
        debounce.Start()
        
    member _.Jobs : JobsViewModel = jobs
    
    member this.CharacterLevel
        with get() = characterLevel
        and set (v: int) =
            this.SetValue(&characterLevel, v)
            announce ()
    
    member this.ItemLevel
        with get() =
            itemLevelLimit
            |> Option.defaultValue maxItemLevel
            |> min maxItemLevel
        and set (v: int) =
            if v <> this.ItemLevel then
                itemLevelLimit <- if v >= maxItemLevel then None else Some v
                this.RaisePropertyChanged(nameof this.ItemLevel)
                announce ()
            
    member this.OnlyCrafted
        with get() = onlyCrafted
        and set (v: bool) =
            this.SetValue(&onlyCrafted, v)
            announce ()
            
    member this.ApplyCrafterProfile
        with get() = useProfile
        and set (v: bool) =
            this.SetValue(&useProfile, v)
            announce ()
            
    member this.EnforceRestricts
        with get() = racialRestrictions
        and set (v: bool) =
            this.SetValue(&racialRestrictions, v)
            announce ()
            
    member _.ItemLevelLimit : int option = itemLevelLimit
    
    member this.HighestItemLevel
        with get() = maxItemLevel
        and set (v: int) =
            if v <> maxItemLevel then
                maxItemLevel <- v
                this.RaisePropertyChanged(nameof this.HighestItemLevel)
                this.RaisePropertyChanged(nameof this.ItemLevel)
            
    member _.ActiveFilterCount : int =
        [
            not (Set.isEmpty jobs.SelectedJobs)
            characterLevel < 100
            itemLevelLimit.IsSome
            racialRestrictions
            onlyCrafted
            useProfile
        ]
        |> List.filter id
        |> List.length
        
    member this.ActiveFilterLabel : string =
        match this.ActiveFilterCount with
        | 0 -> "None Active"
        | n -> $"{n} Active"