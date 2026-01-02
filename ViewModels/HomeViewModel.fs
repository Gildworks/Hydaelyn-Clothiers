namespace Hydaelyn_Clothiers.ViewModels

open ConfigService

open System.Windows.Input
open Hydaelyn_Clothiers.ViewModels.Navigation

// ==== TODO ==== //    
//      FIRST TIME SETUP DIALOG
//      -----------------------------------------
//      The dialog should start with the game path and language selection and be formatted like a Stepper
//      Continuing should ask the user if they'd like to set up a crafter profile, "Yes" should bring them to the Crafter Profiler, "No" to the Patreon setup
//      After setting up or skipping the Crafter Profile, it should ask the user if they'd like to connect to Patreon, "Yes" should launch the Patreon authenticator, "No" should save out the current config
//
//      INVALID GAME PATH DIALOG
//      -----------------------------------------
//      A simplified setup dialog for when the config's game path is invalid, but the config itself is otherwise fine
//      Useful especially for situations in which the user has moved their game install location
//      Purely for updating the game path, no other tabs/settings available for change here
//
//      SETTINGS WINDOW
//      -----------------------------------------
//      Separate dialog from first time setup
//      Save button should be global for any changed settings rather than a per-setting save button
//      Plan to include UI settings (eg font size, theme, etc)
//
//      UPDATE CRAFTER PROFILE DIALOG
//      -----------------------------------------
//      If/when a "Last Updated" field is added to the Crafter Profile, periodically ask the user if they'd like to update their Crafter Profile
//      This dialog should be silenced if the user is at the current level cap and has all currently available master recipe books
//      The user should also have the option to silence this reminder, as well as adjust how frequently it checks in
//
//      MAIN PAGE
//      -----------------------------------------
//      On launch, render a turntable (toggleable camera motion) of a random preset glamour/character (Integrate this as the "spotlight" feature Patreon reward) in main area with "Load this Glam" button
//      Decide on logo SVG or generic "Welcome to Hydaelyn Clothiers" banner portion for menu/navigation area
//      Consider adding small side menu for recent glam/glamc files, especially if embedded thumbnails becomes a thing
//
//      GLAMOUR SPOTLIGHT
//      -----------------------------------------
//      Should hit an API endpoint on the Hydaelyn Clothiers site to grab a random glamour from the pool available
//      Patreon members can submit a number of glamours based on their membership tier
//      Add a reload button to get a different spotlighted glamour
//      Add metadata to the returned glamour data to spotlight the member and their tier (as well as additional information like glamour name, notes, etc)
//      Have a few default presets to display if the API call times or errors out (especially useful for when a user's Internet is down and they're just playing around waiting for it to return)
//      Default presets should show off features unique to Hydaelyn Clothiers
//      Maybe include a few Easter egg glamours as defaults, with low chance of loading (eg, NPC copies, pop culture characters, my own character, etc) with additional fun metadata


type HomeViewModel(initState: InitializationState, navigator: INavigator) =
    inherit ViewModelBase()

    member val ShowFirstTimeSteup =
        match initState with
        | ValidConfig _ | InvalidGamePath -> false
        | NoConfig | InvalidConfig _ -> true

    member val ShowGamePathSetup =
        match initState with
        | InvalidGamePath -> true
        | _ -> false

    member val InitializationStateMessage =
        match initState with
        | ValidConfig _ -> "Configuration file is present and valid, game path is valid, ready to go!"
        | InvalidGamePath -> "Configuration is present and valid, but the game path is invalid. Will show the game path dialog."
        | InvalidConfig msg -> $"Configuration is present but invalid. {msg} Showing first time setup."
        | NoConfig -> "Configuration not found. Showing first time setup."

    member _.NewCharacterCommand : ICommand =
        SimpleCommand(fun _ ->
            let vm = CharacterViewModel()
            navigator.Navigate vm
        )

    member _.NewGlamourCommand : ICommand =
        SimpleCommand(fun _ ->
            let vm = GlamourViewModel()
            navigator.Navigate vm
        )