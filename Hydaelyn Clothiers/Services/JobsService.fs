namespace Hydaelyn_Clothiers.Services


open xivModdingFramework.Exd.FileTypes


// Jobs enum (with display names)
type Job =
    | GLA | PGL | MRD | LNC | ARC | CNJ | THM
    | CRP | BSM | ARM | GSM | LTW | WVR | ALC | CUL
    | MIN | BTN | FSH
    | PLD | MNK | WAR | DRG | BRD | WHM | BLM
    | ACN | SMN | SCH | ROG | NIN | MCH | DRK | AST
    | SAM | RDM | BLU | GNB | DNC | RPR | SGE
    | VPR | PCT
    // Jobs/Classes added after I made the initial list (eg Beastmaster or any of the Evercold classes)
    // Calling these out because they may make the ordering weird.
    
    static member ToDisplayName = function
        | GLA -> "Gladiator" | PGL -> "Pugilist" | MRD -> "Marauder" | LNC -> "Lancer" | ARC -> "Archer" | CNJ -> "Conjurer" | THM -> "Thaumaturge"
        | CRP -> "Carpenter" | BSM -> "Blacksmith" | ARM -> "Armorer" | GSM -> "Goldsmith" | LTW -> "Leatherworker" | WVR -> "Weaver" | ALC -> "Alchemist" | CUL -> "Culinarian"
        | MIN -> "Miner" | BTN -> "Botanist" | FSH -> "Fisher"
        | PLD -> "Paladin" | MNK -> "Monk" | WAR -> "Warrior" | DRG -> "Dragoon" | BRD -> "Bard" | WHM -> "White Mage" | BLM -> "Black Mage"
        | ACN -> "Arcanist" | SMN -> "Summoner" | SCH -> "Scholar" | ROG -> "Rogue" | NIN -> "Ninja" | MCH -> "Machinist" | DRK -> "Dark Knight" | AST -> "Astrologian"
        | SAM -> "Samurai" | RDM -> "Red Mage" | BLU -> "Blue Mage" | GNB -> "Gunbreaker" | DNC -> "Dancer" | RPR -> "Reaper" | SGE -> "Sage"
        | VPR -> "Viper" | PCT -> "Pictomancer"


// Role Enum (With display names)
type Role =
    | Tank | Healer | MeleeDps | RangedDps | MagicDps | Crafter | Gatherer
    static member ToDisplayName = function
        | Tank -> "Tank"
        | Healer -> "Healer"
        | MeleeDps -> "Melee DPS" | RangedDps -> "Physical Ranged DPS" | MagicDps -> "Magic Ranged DPS"
        | Crafter -> "Disciples of the Hand" | Gatherer -> "Disciples of the Land"

// Jobs with reference to Exd data
module Jobs =
    let all : Job list =
        [
            GLA; PGL; MRD; LNC; ARC; CNJ; THM;
            CRP; BSM; ARM; GSM; LTW; WVR; ALC; CUL;
            MIN; BTN; FSH;
            PLD; MNK; WAR; DRG; BRD; WHM; BLM;
            ACN; SMN; SCH; ROG; NIN; MCH; DRK; AST;
            SAM; RDM; BLU; GNB; DNC; RPR; SGE;
            VPR; PCT
        ]

    let jobColumns : (int * Job) list =
        [
            2, GLA; 3, PGL; 4, MRD; 5, LNC; 6, ARC; 7, CNJ; 8, THM;
            9, CRP; 10, BSM; 11, ARM; 12, GSM; 13, LTW; 14, WVR; 15, ALC; 16, CUL;
            17, MIN; 18, BTN; 19, FSH;
            20, PLD; 21, MNK; 22, WAR; 23, DRG; 24, BRD; 25, WHM; 26, BLM;
            27, ACN; 28, SMN; 29, SCH; 30, ROG; 31, NIN; 32, MCH; 33, DRK; 34, AST;
            35, SAM; 36, RDM; 37, BLU; 38, GNB; 39, DNC; 40, RPR; 41, SGE;
            42, VPR; 43, PCT
        ]
    
    let rowOf (job: Job) : int =
        jobColumns |> List.pick (fun (column, other) -> if other = job then Some (column - 1) else None)
        
    // Assign Jobs to Roles
    let jobRole = function
        | GLA | PLD | MRD | WAR | DRK | GNB                         -> Tank
        | CNJ | WHM | SCH | AST | SGE                               -> Healer
        | ARC | BRD | MCH | DNC                                     -> RangedDps
        | PGL | MNK | LNC | DRG | ROG | NIN | SAM | RPR | VPR       -> MeleeDps
        | THM | BLM | ACN | SMN | RDM | BLU | PCT                   -> MagicDps
        | CRP | BSM | ARM | GSM | LTW | WVR | ALC | CUL             -> Crafter
        | MIN | BTN | FSH                                           -> Gatherer
        
    let roleOrder = [Tank; Healer; RangedDps; MeleeDps; MagicDps; Crafter; Gatherer ]
    let byRole : (Role * Job list) list =
        roleOrder |> List.map (fun r -> r, all |> List.filter (fun j -> jobRole j = r))

    /// Parse a row to assign the jobs that can equip it
    let jobsFromRow (row: Ex.ExdRow) : Set<Job> =
        jobColumns
        |> List.choose (fun (col, job) ->
            match row.GetColumn(col) :?> bool with
            | true -> Some job
            | false -> None
        )
        |> Set.ofList


    // Helpers
    let allJobs : Set<Job> = all |> Set.ofList
    let noJobs  : Set<Job> = Set.empty

    let canEquip (job: Job) (equipSet: Set<Job>) = Set.contains job equipSet