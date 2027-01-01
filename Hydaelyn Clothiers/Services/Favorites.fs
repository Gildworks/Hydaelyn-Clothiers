module Favorites

open System

type Shelf(key: string) =
    let changed : Event<unit> = Event<unit>()
    
    let list () : string list =
        match UiPreferences.get key with
        | None -> []
        | Some stored ->
            stored.Split(',', StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
            |> Array.distinct
            |> Array.toList
            
    let store (favorites: string list) : unit =
        UiPreferences.set key (if favorites.IsEmpty then None else Some (String.Join(",", favorites)))
        changed.Trigger()
        
    member _.Changed : IEvent<unit> = changed.Publish
    member _.List() : string list = list ()
    member _.Contains (favorite: string) : bool = List.contains favorite (list ())
    member _.Toggle (favorite: string) : unit =
        let now = list ()
        store (if List.contains favorite now then List.filter ((<>) favorite) now else now @ [ favorite ])
    member _.Keep() : unit -> unit =
        let favorites = list ()
        fun () -> if list () <> favorites then store favorites
  
        
let animations : Shelf = Shelf "favoriteAnimations"
let dyes       : Shelf = Shelf "favoriteDyes"