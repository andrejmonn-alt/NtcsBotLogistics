namespace NtcsBotAi.Profiles.Neurotrauma;

/// <summary>Affliction and item IDs of Neurotrauma CS used by the profile (03). Never a loose string in the packs.</summary>
public static class NtIds
{
    // Afflictions
    public const string Bleeding = "bleeding";
    public const string ArterialCut = "arterialcut";
    public const string Tourniqueted = "tourniqueted";
    public const string BluntTrauma = "blunttrauma";
    public const string Bandaged = "bandaged";
    public const string SuturedWound = "suturedw";
    public const string InternalDamage = "internaldamage";
    public const string GunshotWound = "gunshotwound";
    public const string Lacerations = "lacerations";
    public const string BiteWounds = "bitewounds";
    public const string ExplosionDamage = "explosiondamage";

    public const string CardiacArrest = "cardiacarrest";
    public const string Fibrillation = "fibrillation";
    public const string IncreasedHeartRate = "increasedheartrate";
    public const string BloodLoss = "bloodloss";
    public const string BloodPressure = "bloodpressure";
    public const string AfAdrenaline = "afadrenaline";
    public const string Acidosis = "acidosis";
    public const string Alkalosis = "alkalosis";
    public const string AfSaline = "afsaline";
    public const string AfRingers = "afringerssolution";

    public const string RespiratoryArrest = "respiratoryarrest";
    public const string Neurotrauma = "neurotrauma";
    public const string Hypoxemia = "hypoxemia";
    public const string TraumaticShock = "traumaticshock";
    public const string Pneumothorax = "pneumothorax";
    public const string Tamponade = "tamponade";
    public const string NeedleCatheter = "needlec";
    public const string OrganDamage = "organdamage";
    public const string OpiateOverdose = "opiateoverdose";
    public const string OxygenLow = "oxygenlow";

    public const string FracturedExtremity = "fracturedextremity";
    public const string PlasterCast = "plastercast";
    public const string BandagedDirty = "bandageddirty";
    public const string Dislocation = "dislocation";
    public const string FracturedNeck = "fracturedneck";
    public const string FracturedRibs = "fracturedribs";
    public const string SeverePain = "severepain";
    public const string Analgesia = "analgesia";
    public const string Burn = "burn";
    public const string Ointmented = "ointmented";
    public const string ForeignBody = "foreignbody";

    public const string InfectedWound = "infectedwound";
    public const string AorticRupture = "aorticrupture";
    public const string CarotidArterialCut = "carotidarterialcut";
    public const string InternalBleeding = "internalbleeding";
    public const string Gangrene = "gangrene";
    public const string FracturedSkull = "fracturedskull";
    public const string SpinalCordInjury = "spinalcordinjury";
    public const string Stroke = "stroke";
    public const string Unconsciousness = "unconsciousness";
    public const string Anesthesia = "anesthesia";

    // Surgical steps, per limb
    public const string SurgeryIncision = "surgeryincision";
    public const string ClampedBleeding = "clampedbleeding";
    public const string RetractedSkin = "retractedskin";
    public const string DrilledBones = "drilledbones";
    public const string SawedBones = "sawedbones";

    // Itens
    public const string Tourniquet = "tourniquet";
    public const string AntiBleeding1 = "antibleeding1";
    public const string AntiBleeding2 = "antibleeding2";
    public const string AntiBleeding3 = "antibleeding3";
    public const string Suture = "suture";
    public const string AntiBloodLoss2 = "antibloodloss2";
    public const string AntiBloodLoss1 = "antibloodloss1";
    public const string RingersSolution = "ringerssolution";
    public const string Adrenaline = "adrenaline";
    public const string Aed = "aed";
    public const string Defibrillator = "defibrillator";
    public const string Naloxone = "antinarc";
    public const string Bvm = "bvm";
    public const string OxygenTank = "oxygentank";
    public const string OxygeniteTank = "oxygenitetank";
    public const string Needle = "needle";
    public const string Gypsum = "gypsum";
    public const string Morphine = "antidama1";
    public const string Ointment = "ointment";
    public const string GelIcePack = "gelipack";
    public const string Iced = "iced";
    public const string Tweezers = "tweezers";
    public const string TraumaShears = "traumashears";
    public const string AntisepticSpray = "antisepticspray";
    public const string Antiseptic = "antiseptic";

    // Surgery: kit tools (triggered by NT's buttons) and consumables
    public const string AdvScalpel = "advscalpel";
    public const string AdvHemostat = "advhemostat";
    public const string AdvRetractors = "advretractors";
    public const string SurgicalDrill = "surgicaldrill";
    public const string SurgerySaw = "surgerysaw";
    public const string OsteosynthesisImplants = "osteosynthesisimplants";
    public const string SpinalImplant = "spinalimplant";
    public const string Drainage = "drainage";
    public const string SurgeryKit = "surgerykit";
    public const string Propofol = "propofol";
    public const string Antiparalysis = "antiparalysis";

    /// <summary>Tools that reduce a dislocation.</summary>
    public static readonly string[] Wrenches = ["wrench", "heavywrench", "wrenchhardened", "repairpack"];

    /// <summary>The eight blood packs: O− (antibloodloss2) and the typed ones.</summary>
    public static readonly string[] BloodPacks =
    [
        AntiBloodLoss2, "bloodpacko_positive", "bloodpacka_negative", "bloodpacka_positive",
        "bloodpackb_negative", "bloodpackb_positive", "bloodpackab_negative", "bloodpackab_positive",
    ];

    /// <summary>Prefix of the typed blood packs: bloodpack{o|a|b|ab}_{positive|negative}.</summary>
    public const string BloodPackPrefix = "bloodpack";

    // Toxicology (affliction audit): the base-game AI does not act under NT, so without this nobody treated it
    public const string Stasis = "stasis";

    /// <summary>Batteries that the AED and the defibrillator accept (the base game's mobilebattery tag).</summary>
    public static readonly string[] Batteries = ["batterycell", "fulguriumbatterycell"];

    /// <summary>NTCS Bot Logistics: Neurotrauma's AutoPulse, and the buff it gives while worn with a charged battery.</summary>
    public const string AutoPulse = "autocpr";
    public const string CprBuffAuto = "cpr_buff_auto";
    public const string HuskInfection = "huskinfection";
    public const string CyanidePoisoning = "cyanidepoisoning";
    public const string SufforinPoisoning = "sufforinpoisoning";
    public const string MorbusinePoisoning = "morbusinepoisoning";
    public const string DeliriuminePoisoning = "deliriuminepoisoning";
    public const string RadiationSickness = "radiationsickness";
    public const string Sepsis = "sepsis";
    public const string AfAntibiotics = "afantibiotics";

    // NTCS Bot Logistics: infected abdominal cavity (gunshots to the torso) and its cleaning with saline from the antiseptic sprayer.
    public const string InfectedCavity = "infectedcavity";
    public const string CaviClean = "caviclean";
    public const string HeartAttack = "heartattack";

    /// <summary>Not an NT affliction: the mod's own reading for a severed arm or leg (see PatientReader).</summary>
    public const string Severed = "ntcs_severed";
    public const string HemotransfusionShock = "hemotransfusionshock";
    public const string Streptokinase = "streptokinase";
    public const string Calyxanide = "calyxanide";
    public const string CyanideAntidote = "cyanideantidote";
    public const string SufforinAntidote = "sufforinantidote";
    public const string MorbusineAntidote = "morbusineantidote";
    public const string DeliriumineAntidote = "deliriumineantidote";
    public const string AntiRad = "antirad";
    public const string Antibiotics = "antibiotics";

    // Supply conservation (ADR-0022): what decides whether a minor finding heals on its own
    public const string Immunity = "immunity";
    public const string LiverDamage = "liverdamage";
    public const string AfStreptokinase = "afstreptokinase";
    public const string AfImmunosuppressant = "afimmunosuppressant";
    public const string Stun = "stun";

    // Profile conditions
    public const string ArrestCondition = "cardiac_arrest";
}
