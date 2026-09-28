namespace Hydaelyn_Clothiers.Services

open System.Threading.Tasks

open ConfigService

//Cache so that expensive data reads only have to run once on app load.
type AsyncCache<'T>(load: unit -> Async<'T>) =
    let gate = obj ()
    let mutable cached : Task<'T> option = None

    member _.Get() : Async<'T> =
        let task =
            lock gate (fun () ->
                match cached with
                | Some existing -> existing
                | None ->
                    let started = Async.StartAsTask(load ())
                    cached <- Some started
                    started
            )
        Async.AwaitTask task