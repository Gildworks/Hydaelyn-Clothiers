namespace Hydaelyn_Clothiers.ViewModels

open System.Collections.ObjectModel

open System.ComponentModel
open Hydaelyn_Clothiers.Services

type JobViewModel(job: Job, icons: IIconService, crafterLevels: Map<string, int>) =
    inherit ViewModelBase()
    
    let mutable _isSelected = false
    let mutable _classLevel =
        crafterLevels |> Map.tryFind (Job.ToDisplayName job) |> Option.defaultValue 1

    let colorIcon = icons.JobIcon job |> Option.toObj
    let greyscaleIcon = icons.JobIconInactive job |> Option.toObj
    
    member _.JobType  = job
    member _.JobName = Job.ToDisplayName job
    member _.ColorIcon = colorIcon
    member _.GreyscaleIcon = greyscaleIcon
    member this.IsSelected
        with get() = _isSelected
        and set v = this.SetValue(&_isSelected, v)
    member this.ClassLevel
        with get() = _classLevel
        and set v = this.SetValue(&_classLevel, v)
            
            
type RoleViewModel(role: Role, jobs: JobViewModel seq) =
    inherit ViewModelBase()
    let jobs = ObservableCollection<JobViewModel>(jobs)
    member _.Role                               = role
    member _.RoleName                          = Role.ToDisplayName role
    member _.Jobs      = jobs
    
    
type JobsViewModel(icons: IIconService, crafterLevels: Map<string, int>) =
    inherit ViewModelBase()
    
    let selectionChanged = Event<unit>()
    
    let vmFor = Jobs.all |> List.map (fun j -> j, JobViewModel(j, icons, crafterLevels)) |> dict
    
    let roles =
        Jobs.byRole
        |> List.map (fun (role, js) -> RoleViewModel(role, js |> List.map (fun j -> vmFor[j])))
        |> ObservableCollection<RoleViewModel>
        
    do
        for vm in vmFor.Values do
            (vm :> INotifyPropertyChanged).PropertyChanged.Add(fun e ->
                if e.PropertyName = nameof vm.IsSelected then selectionChanged.Trigger()
            )
    member _.Roles = roles
    
    member _.SelectedJobs : Set<Job> =
        vmFor.Values
        |> Seq.filter (fun vm -> vm.IsSelected)
        |> Seq.map (fun vm -> vm.JobType)
        |> Set.ofSeq
        
    [<CLIEvent>]
    member _.SelectionChanged = selectionChanged.Publish