module Startup

open ConfigService

open Hydaelyn_Clothiers.Services
open Hydaelyn_Clothiers.Services.CharacterService

let private applyDefaultIdentity (config: Config) =
    match config.DefaultIdentity with
    | Some identity ->
        let character = CharacterState.character
        character.SetCharacterRace identity.Race
        character.SetCharacterTribe identity.Tribe
        character.SetCharacterGender identity.Gender
    | None -> ()
    
let private applyDefaults (config: Config) =
    match Map.tryFind (CharacterDocument.activeSlot ()) config.Plates |> Option.bind CharacterDocument.parse with
    | Some document ->
        applyDefaultIdentity { config with DefaultIdentity = Some (CharacterDocument.identityOf document) }
        CharacterDocument.applyInBackground document
    | None -> applyDefaultIdentity config
    
    
let run (state: InitializationState) =
    match state with
    | ValidConfig config ->
        applyDefaults config
        CrafterData.get () |> Async.Ignore |> Async.Start
    | _ -> ()