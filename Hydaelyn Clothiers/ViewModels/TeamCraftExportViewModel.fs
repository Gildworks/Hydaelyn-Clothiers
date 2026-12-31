namespace Hydaelyn_Clothiers.ViewModels

open GearItemService

open Hydaelyn_Clothiers.Services

open Serilog

open System
open System.Collections.ObjectModel
open System.ComponentModel
open System.Windows.Input

type RecipeOption =
    {
        Recipe  : CraftingInfo option
        Label   : string
    }
    override this.ToString() = this.Label
    
module RecipeOption =
    let describe (recipe: CraftingInfo) =
        let stars = if recipe.RecipeStars > 0 then " " + String('★', recipe.RecipeStars) else ""
        let book =
            if recipe.MasterBook.Book = MasterBook.noBook then ""
            else $" ({recipe.MasterBook.DisplayName})"
        $"{Jobs.displayName recipe.Job}, Level {recipe.RecipeLevel}{stars}{book}"
        
    let ofRecipe (recipe: CraftingInfo option) =
        match recipe with
        | Some r -> { Recipe = Some r; Label = describe r }
        | None -> { Recipe = None; Label = "Let TeamCraft Ask" }
        
type ExportLineViewModel(line: TeamCraftExport.ExportLine, chosen: CraftingInfo option) =
    inherit ViewModelBase()
    
    let mutable included = true
    let mutable quantity = line.Quantity
    let options =
        if line.Recipes.Length > 1 then
            RecipeOption.ofRecipe None :: (line.Recipes |> List.map (Some >> RecipeOption.ofRecipe))
        else []
    let mutable selected = RecipeOption.ofRecipe chosen
    
    member _.Name = line.Name
    member _.IsDye = line.IsDye
    member this.IsIncluded
        with get() = included
        and set (v: bool) =
            if v <> included then
                included <- v
                this.RaisePropertyChanged(nameof this.IsIncluded)
    member this.Quantity
        with get() = quantity
        and set (v: int) =
            let v = max 1 v
            if v <> quantity then
                quantity <- v
                this.RaisePropertyChanged(nameof this.Quantity)
    member _.HasRecipeChoice = not options.IsEmpty
    member _.RecipeOptions = options
    member this.SelectedRecipe
        with get() = selected
        and set(v: RecipeOption) =
            if not (obj.ReferenceEquals(v, null)) && v <> selected then
                selected <- v
                this.RaisePropertyChanged(nameof this.SelectedRecipe)
    member _.RecipeText =
        match line.Recipes with
        | [ only ] -> RecipeOption.describe only
        | [] -> "Not Crafted"
        | _ -> ""
    member this.HasRecipeText = not this.HasRecipeChoice && not (String.IsNullOrEmpty this.RecipeText)
    member _.Entry : int * int option * int =
        line.ItemId, (selected.Recipe |> Option.map (fun r -> r.RecipeId)), quantity
    
type TeamCraftExportViewModel() as this =
    inherit ViewModelBase()
    
    let closeRequested = Event<unit>()
    let gear = ObservableCollection<ExportLineViewModel>()
    let dyes = ObservableCollection<ExportLineViewModel>()
    let mutable loading = true
    let mutable message = ""
    
    let included () =
        Seq.append gear dyes |> Seq.filter (fun l -> l.IsIncluded) |> List.ofSeq
        
    let populate (lines: TeamCraftExport.ExportLine list) =
        let profile = ConfigService.Current() |> Option.bind (fun c -> c.CrafterProfile)
        for line in lines do
            let vm = ExportLineViewModel(line, TeamCraftExport.defaultRecipe profile line.Recipes)
            (vm :> INotifyPropertyChanged).PropertyChanged.Add(fun e ->
                if e.PropertyName = nameof vm.IsIncluded then this.RaisePropertyChanged(nameof this.CanExport)    
            )
            (if line.IsDye then dyes else gear).Add vm
        loading <- false
        for name in [ nameof this.IsLoading; nameof this.HasGear; nameof this.HasDyes; nameof this.IsEmpty; nameof this.CanExport ] do
            this.RaisePropertyChanged(name)
    
    let setMessage (text: string) =
        message <- text
        this.RaisePropertyChanged(nameof this.Message)
        this.RaisePropertyChanged(nameof this.HasMessage)
        
    let export (link: string -> Uri) (appName: string) =
        let entries = included () |> List.map (fun l -> l.Entry)
        if not entries.IsEmpty then
            async {
                let! opened = AppWindows.openUri (link (TeamCraftExport.importString entries))
                if opened then closeRequested.Trigger()
                else AppWindows.onUi (fun () -> setMessage $"{appName} could not be opened.")
            } |> Async.StartImmediate
            
    do
        async {
            try
                let! lines = TeamCraftExport.collect ()
                AppWindows.onUi (fun () -> populate lines)
            with ex ->
                Log.Error("Could not build the TeamCraft list: {Exception}", ex)
                AppWindows.onUi (fun () ->
                    populate []
                    setMessage "The crafting list could not be built from the game data.")
        } |> Async.StartImmediate
        
    member _.Gear = gear
    member _.Dyes = dyes
    member _.IsLoading = loading
    member _.HasGear = gear.Count > 0
    member _.HasDyes = dyes.Count > 0
    member _.IsEmpty = not loading && gear.Count = 0 && dyes.Count = 0
    member _.CanExport = not loading && not (included ()).IsEmpty
    member _.Message = message
    member _.HasMessage = not (String.IsNullOrEmpty message)
    
    member _.OpenWebCommand : ICommand =
        SimpleCommand(fun _ -> export TeamCraftExport.webLink "TeamCraft Web App")
    
    member _.OpenDesktopCommand : ICommand =
        SimpleCommand(fun _ -> export TeamCraftExport.desktopLink "TeamCraft Desktop App")
        
    member _.CloseCommand : ICommand =
        SimpleCommand(fun _ -> closeRequested.Trigger())
        
    interface AppWindows.IDialogContent with
        member _.Title = "TeamCraft Export"
        member _.CloseRequested = closeRequested.Publish