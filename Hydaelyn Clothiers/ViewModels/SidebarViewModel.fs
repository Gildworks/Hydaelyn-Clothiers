namespace Hydaelyn_Clothiers.ViewModels

open System
open System.Collections.Generic
open System.Globalization
open System.Windows.Input

type SidePane =
    {
        Key             : string
        GlamourOnly     : bool
        DefaultWidth    : float
        Content         : unit -> ViewModelBase
    }
    
type SidebarViewModel(editors: Editors) as this =
    inherit ViewModelBase()
    
    let panes : SidePane list =
        [
            {
                Key = "Filters"
                GlamourOnly = true
                DefaultWidth = 300.0
                Content = fun () -> editors.Filters
            }
            {
                Key = "Animations"
                GlamourOnly = false
                DefaultWidth = 320.0
                Content = fun () -> editors.Animation
            }
        ]
        
    let mutable chosen : string option = None
    let mutable inEditor : bool = false
    let mutable inGlamour : bool = false
    
    let offered (pane: SidePane) : bool = inEditor && (inGlamour || not pane.GlamourOnly)
    let openPane () : SidePane option = chosen |> Option.bind (fun key -> panes |> List.tryFind (fun pane -> pane.Key = key && offered pane))
    let widthKey (pane: SidePane) : string = $"paneWidth{pane.Key}"
    
    let minWidth, maxWidth = 240.0, 900.0
    
    let widths : Dictionary<string, float> =
        panes
        |> List.map (fun pane ->
            let stored =
                UiPreferences.get (widthKey pane)
                |> Option.bind (fun text ->
                    match Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture) with
                    | true, width -> Some width
                    | _ -> None
                )
            KeyValuePair(pane.Key, stored |> Option.defaultValue pane.DefaultWidth |> max minWidth |> min maxWidth)
        )
        |> fun widths -> Dictionary<string, float>(widths)
        
    let raise () : unit =
        for name in
            [
                nameof this.IsRailVisible; nameof this.InGlamour
                nameof this.IsPaneOpen; nameof this.ActivePane; nameof this.PaneWidth
                nameof this.IsFilterOpen; nameof this.IsAnimationOpen
            ] do
                this.RaisePropertyChanged(name)
                
    let isOpen (key: string) : bool = openPane () |> Option.exists (fun pane -> pane.Key = key)
    
    member _.ShowFor (view: obj) : unit =
        inGlamour <- (view :? GlamourViewModel)
        inEditor <- inGlamour || (view :? CharacterViewModel)
        raise ()
        
    member _.IsRailVisible : bool = inEditor
    member _.InGlamour : bool = inGlamour
    member _.IsPaneOpen : bool = (openPane ()).IsSome
    member _.ActivePane : ViewModelBase | null = openPane () |> Option.map (fun pane -> pane.Content ()) |> Option.toObj
    member _.IsFilterOpen : bool = isOpen "Filters"
    member _.IsAnimationOpen : bool = isOpen "Animations"
    
    member _.TogglePaneCommand : ICommand =
        SimpleCommand(fun param ->
            match param with
            | :? string as key ->
                chosen <- if isOpen key then None else Some key
                raise ()
            | _ -> ()
        )
        
    member this.PaneWidth
        with get () = openPane () |> Option.map (fun pane -> widths[pane.Key]) |> Option.defaultValue 0.0
        and set (v: float) =
            match openPane () with
            | Some pane ->
                widths[pane.Key] <- v |> max minWidth |> min maxWidth
                this.RaisePropertyChanged(nameof this.PaneWidth)
            | None -> ()
            
    member _.KeepWidth() : unit =
        openPane ()
        |> Option.iter (fun pane ->
            UiPreferences.set (widthKey pane) (Some (widths[pane.Key].ToString("0", CultureInfo.InvariantCulture)))
        )