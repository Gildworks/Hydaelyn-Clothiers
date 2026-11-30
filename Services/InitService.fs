module InitService

open ConfigService

let mutable initResult : Result<InitializationState, exn> option = None