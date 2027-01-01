namespace Hydaelyn_Clothiers

open Avalonia.Controls
open Avalonia.Controls.Templates

open Hydaelyn_Clothiers.ViewModels
open Hydaelyn_Clothiers.Views

open Serilog

type ViewLocator() =
    interface IDataTemplate with
        member _.Match(data) =
            data :? ViewModelBase

        member _.Build(data) : Control =
            match data with
            | :? HomeViewModel -> HomeView()
            | :? CharacterViewModel -> CharacterView()
            | :? GlamourViewModel -> GlamourView()
            | :? FilterPaneViewModel -> FilterPaneView()
            | :? AnimationPaneViewModel -> AnimationPaneView()
            | :? AppCommandsViewModel -> AppCommandsView()
            | :? SettingsViewModel -> SettingsView()
            | :? GameSettingsViewModel -> GameSettingsView()
            | :? CrafterProfileViewModel -> CrafterProfileView()
            | :? PatreonViewModel -> PatreonView()
            | :? DefaultsViewModel -> DefaultsView()
            | :? FirstRunViewModel -> FirstRunView()
            | :? TeamCraftExportViewModel -> TeamCraftExportView()
            | _ ->
                Log.Warning("View for {ViewName} not registered. Check the ViewLocator to make sure it's there, dummy", data.GetType().FullName)
                TextBlock(Text = $"No view for {data.GetType().FullName}")