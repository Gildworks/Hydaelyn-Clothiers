namespace HCAnim

open System.Collections.Concurrent
open System.Threading
open System.Threading.Tasks

module AnimationBaker =

    let private queue = new BlockingCollection<unit -> unit>()

    let mutable private startFailure : exn option = None

    let private worker =
        lazy (
            let thread =
                Thread(
                    (fun () ->
                        try Runtime.initialize ()
                        with ex -> startFailure <- Some ex
                        for work in queue.GetConsumingEnumerable() do
                            work ()
                    ),
                    IsBackground = true,
                    Name = "HCAnim.Baker"
                )
            thread.Start()
            thread)

    let private runOnWorker (f: unit -> 'T) : Async<'T> =
        worker.Force() |> ignore
        let tcs = TaskCompletionSource<'T>(TaskCreationOptions.RunContinuationsAsynchronously)
        queue.Add(fun () ->
            match startFailure with
            | Some ex -> tcs.SetException ex
            | None ->
                try tcs.SetResult(f ())
                with ex -> tcs.SetException ex
        )
        Async.AwaitTask tcs.Task

    let bake (sklbBytes: byte[]) (papBytes: byte[]) (clipIndex: int) (fps: float32 option) : Async<BakedAnimation> =
        runOnWorker (fun () ->
            use skeleton = FFXIV.loadSkeleton sklbBytes
            use pap = FFXIV.loadPap papBytes
            if clipIndex < 0 || clipIndex >= pap.Clips.Length then
                raise (AnimToolsError $"Clip index {clipIndex} out of range (pap has {pap.Clips.Length} clips).")
            FFXIV.bake skeleton pap[clipIndex] fps)

    let bakeFirstClip (sklbBytes: byte[]) (papBytes: byte[]) : Async<BakedAnimation> =
        bake sklbBytes papBytes 0 None
