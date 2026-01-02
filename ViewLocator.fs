namespace Hydaelyn_Clothiers

open Avalonia.Controls
open Avalonia.Controls.Templates
open Hydaelyn_Clothiers.ViewModels
open Hydaelyn_Clothiers.Views

type ViewLocator() =
    interface IDataTemplate with
        member _.Match(data) =
            data :? ViewModelBase

        member _.Build(data) : Control =
            match data with
            | :? HomeViewModel -> HomeView()
            //| :? CharacterViewModel -> CharacterView()
            | :? GlamourViewModel -> GlamourView()
            | _ ->
                TextBlock(Text = $"No view for {data.GetType().FullName}")
