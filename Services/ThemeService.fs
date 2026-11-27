module ThemeService

open Avalonia
open Avalonia.Styling

open System

[<Literal>]
let Light = "Light"

[<Literal>]
let Dark = "Dark"

[<Literal>]
let private PreferenceKey = "theme"

let mutable private stored : string option = None
let private changed = Event<unit>()
let Changed = changed.Publish

let private variantOf (theme: string) =
    if theme = Dark then ThemeVariant.Dark else ThemeVariant.Light
    
let private readPreference () =
    match UiPreferences.get PreferenceKey with
    | Some t when String.Equals(t, Light, StringComparison.OrdinalIgnoreCase) -> Some Light
    | Some t when String.Equals(t, Dark, StringComparison.OrdinalIgnoreCase) -> Some Dark
    | _ -> None
    
let isDark () =
    match Application.Current with
    | null -> false
    | app -> ThemeVariant.Dark.Equals app.ActualThemeVariant
    
let current () = if isDark () then Dark else Light
let isFollowingSystem () = stored.IsNone

let initialize () =
    stored <- readPreference ()
    match Application.Current, stored with
    | null, _ -> ()
    | app, Some theme -> app.RequestedThemeVariant <- variantOf theme
    | _, None -> ()
    
let toggle () =
    match Application.Current with
    | null -> ()
    | app ->
        let next = if isDark () then Light else Dark
        app.RequestedThemeVariant <- variantOf next
        stored <- Some next
        UiPreferences.set PreferenceKey stored
        changed.Trigger()
        
let followsSystem () =
    match Application.Current with
    | null -> ()
    | app ->
        app.RequestedThemeVariant <- ThemeVariant.Default
        stored <- None
        UiPreferences.set PreferenceKey None
        changed.Trigger()
        
let preference () : string option = stored

let setPreference (theme: (string | null) option) =
    match theme with
    | None -> followsSystem ()
    | Some requested ->
        match Application.Current with
        | null -> ()
        | app ->
            let theme = if requested = Dark then Dark else Light
            app.RequestedThemeVariant <- variantOf theme
            stored <- Some theme
            UiPreferences.set PreferenceKey stored
            changed.Trigger()