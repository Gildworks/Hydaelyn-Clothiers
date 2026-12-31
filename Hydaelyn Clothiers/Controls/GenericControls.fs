namespace Hydaelyn_Clothiers.Controls

open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.Input
open Avalonia.VisualTree

//Command Toggle - It's just a slightly differently styled Toggle Button
type CommandToggle() =
    inherit ToggleButton()
    
    //Setting it up so the binding controls whether a toggle button is lit or not, cause otherwise it's confusing.
    override _.StyleKeyOverride = typeof<ToggleButton>
    
    override _.Toggle() = ()
    
    
//Navigable Uniform Grid - Uniform Grid that can be navigated using the Arrow Keys
type NavigableUniformGrid() =
    inherit UniformGrid()
    
    //Making the Icon/Image lists navigable with the arrow keys
    member private this.ChildHolding (element: IInputElement | null) : Control | null =
        let rec climb (visual: Visual | null) : Control | null =
            match visual with
            | null -> null
            | visual ->
                match visual.GetVisualParent() with
                | parent when obj.ReferenceEquals(parent, this) ->
                    match visual with
                    | :? Control as control -> control
                    | _ -> null
                | parent -> climb parent
        match element with
        | :? Visual as visual -> climb visual
        | _ -> null
        
    interface INavigableContainer with
        member this.GetControl(direction: NavigationDirection, from: IInputElement | null, wrap: bool) : IInputElement | null =
            let children = this.Children |> Seq.filter _.IsVisible |> Array.ofSeq
            let count = children.Length
            if count = 0 then null
            else
                let columns =
                    if this.Columns > 0 then this.Columns
                    else max 1 (int (ceil (sqrt ( float count))))
                let current =
                    match this.ChildHolding from with
                    | null -> -1
                    | child -> System.Array.IndexOf(children, child)
                let lastRow = (count - 1) / columns
                
                let target =
                    match direction with
                    | NavigationDirection.First -> 0
                    | NavigationDirection.Last -> count - 1
                    | _ when current < 0 -> 0
                    | NavigationDirection.Left | NavigationDirection.Previous -> current - 1
                    | NavigationDirection.Right | NavigationDirection.Next -> current + 1
                    | NavigationDirection.Up | NavigationDirection.PageUp -> current - columns
                    | NavigationDirection.Down | NavigationDirection.PageDown ->
                        let below = current + columns
                        if below >= count && current / columns < lastRow then count - 1 else below
                    | _ -> current
                    
                let target =
                    if target >= 0 && target < count then target
                    elif not wrap then -1
                    elif target < 0 then count - 1
                    else 0
                let child (index: int) : IInputElement | null = children[index]
                if target < 0 || target = current then null else child target


//Flow Grid - What if the Uniform Grid (And Navigable Uniform Grid) responded to width changes by adjusting the number of columns rather than the column width?
type FlowGrid() =
    inherit NavigableUniformGrid()
    
    member val CellWidth = 130.0 with get, set
    
    override this.MeasureOverride (availableSize: Size): Size =
        if not (System.Double.IsInfinity availableSize.Width) then
            let columns = max 1 (int (availableSize.Width/this.CellWidth))
            if this.Columns <> columns then this.Columns <- columns
        base.MeasureOverride availableSize