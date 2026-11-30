module RenderPane

open Avalonia


// Moving the render pane to a universal element so that it's not being recrated new in every view.
// Technically, this will live below the UI on every view, but is hidden unless the view exposes it.

let private changed = Event<unit>()

let mutable private liveMargin = Thickness(0.0)
let mutable hosts = 0

let mutable referenceVisual : Visual option = None

// Set up a cleanup action so that I'm not leaking resources anymore >.>
let mutable cleanup : (unit -> unit) option = None

let Changed = changed.Publish

let margin () = liveMargin
let isHosted () = hosts > 0


let setMargin (mWidth: Thickness) =
    if mWidth <> liveMargin then
        liveMargin <- mWidth
        changed.Trigger()


let addHost () =
    hosts <- hosts + 1
    changed.Trigger()

let removeHost () =
    hosts <- max 0 (hosts - 1)
    changed.Trigger()