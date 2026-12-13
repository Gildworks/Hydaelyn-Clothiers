namespace Hydaelyn_Clothiers.Services.Models

open Hydaelyn_Clothiers.Services.CharacterService.CharacterService

open Serilog
open System.Collections.Generic

open xivModdingFramework.Models.DataContainers
open xivModdingFramework.Models.Helpers

module FaceParts =
    let private shapeMenus (face: FaceCustomizations) =
        [
            "brw", face.Eyebrows
            "eye", face.EyeShape
            "irs", face.IrisSize
            "nse", face.Nose
            "chk", face.Jaw
            "mth", face.Mouth
            "etc", face.EarShape
        ]
        
    let shapeNames (face: FaceCustomizations) : string list =
        shapeMenus face
        |> List.choose (fun (prefix, option) ->
            if option > 0 then Some $"shp_{prefix}_{(char (int 'a' + option - 1))}"
            else None
        )
        
    let apply (face: FaceCustomizations) (model: TTModel) : TTModel =
        let model = VisibilityFlags.applyVariantMask (uint16 (face.Features &&& 0x7F)) model
        let available = HashSet<string>(model.ShapeNames)
        let wanted = shapeNames face
        let shapes = wanted |> List.filter available.Contains
        for missing in wanted |> List.filter (available.Contains >> not) do
            Log.Debug("Face has no shape key {Shape}; Ignoring that feature", missing)
        if not shapes.IsEmpty then
            ModelModifiers.ApplyShapes(model, List<string>(shapes), false)
        model