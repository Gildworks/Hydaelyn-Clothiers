module ActivityState

open System
open System.Collections.Generic

//What is making the app busy at this moment.
//This is probably a bit granular considering I'm just doing a sort of basic busy/not busy indicator
//But maybe in the future there'll be a status thing in the bottom.
//Or, if nothing else, it could be good for logging.

let private counts = Dictionary<string, int>()
let private order = List<string>()
let private gate = obj()

let mutable private label = String.Empty

let current () = label
let isBusy () = label <> String.Empty

let private refresh () =
    let next = lock gate (fun () -> if order.Count = 0 then String.Empty else order.[order.Count - 1])
    if next <> label then
        label <- next
        Avalonia.Threading.Dispatcher.UIThread.Post(fun () -> UIEvents.publish "ActivityChanged")
        
let start (name: string) =
    lock gate (fun () ->
        match counts.TryGetValue name with
        | true, n -> counts.[name] <- n + 1
        | _ ->
            counts.[name] <- 1
            order.Add name
    )
    refresh ()
    
let finish (name: string) =
    lock gate (fun () ->
        match counts.TryGetValue name with
        | true, n when n > 1 -> counts.[name] <- n - 1
        | true, _ ->
            counts.Remove name |> ignore
            order.Remove name |> ignore
        | _ -> ()
    )
    refresh ()
    
let track (name: string) (work: Async<'T>) : Async<'T> =
    async {
        start name
        try return! work
        finally finish name //Lets busy signals resolve even if the work throws an exception
    }