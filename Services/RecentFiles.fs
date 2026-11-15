module RecentFiles

open System
open System.IO

//Most recent glamour files, either saved or loaded.
//Saved to the UI file rather than the config file so that corruption doesn't mess with app loading.
[<Literal>]
let private Key = "recentGlams"

[<Literal>]
let private Limit = 12 //Arbitrary, can increase if users ask for it

let private isDupe (a: string) (b: string) =
    //Just a quick check for duplicate files so each file only gets added to the list once.
    String.Equals(a, b, StringComparison.OrdinalIgnoreCase)
    
//Last in, first out list
//Doesn't drop missing files, since they could be on a removable drive or something.
//Will probably need to make a dialog at some point for if the user tries to open a file that doesn't exist, though
let list () : string list =
    match UiPreferences.get Key with
    | None -> []
    | Some stored ->
        stored.Split('\n')
        |> Array.map (fun path -> path.Trim())
        |> Array.filter (String.IsNullOrWhiteSpace >> not)
        |> Array.toList
        
//Add a file to the top of the list.
//Remove it from lower in the list if it's already there.
let remember (path: string) =
    let next =
        path :: (list () |> List.filter (fun existing -> not (isDupe existing path)))
        |> List.truncate Limit
    UiPreferences.set Key (Some (String.Join("\n", next)))
    
//Remove a file from the list
//Having this up especially for when thumbnails happen so there can be an x on the card to remove it from the list.
let forget (path: string) =
    let next = list () |> List.filter (fun existing -> not (isDupe existing path))
    UiPreferences.set Key (if List.isEmpty next then None else Some (String.Join("\n", next)))
    
//Does the file exist where it says it does?
let exists (path: string) =
    try File.Exists path with _ -> false