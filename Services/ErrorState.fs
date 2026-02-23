namespace Hydaelyn_Clothiers.Services

// TODO: Create a full error state service to hold and handle various error states
// Currently this is mostly just stubbed with a vague idea of how this might be shaped.

type ErrorClass =
    | DataError
    | MaterialError
    | TextureError
    | ModelError
    | GeometryError
    | SkeletonError
    | RenderError
    | ProgramError


type ErrorState =
    {
        Class       : ErrorClass
        Message     : string
    }