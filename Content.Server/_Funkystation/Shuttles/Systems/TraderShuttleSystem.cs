
using System.Linq;
using System.Numerics;
using System.Threading;
using Content.Server._MACRO.Announcements;
using Content.Server.Access.Systems;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Server.Chat.Systems;
using Content.Server.Communications;
using Content.Server.DeviceNetwork.Systems;
using Content.Server.GameTicking;
using Content.Server.GameTicking.Events;
using Content.Server.Pinpointer;
using Content.Server.RoundEnd;
using Content.Server.Screens.Components;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Events;
using Content.Server.Station.Events;
using Content.Server.Station.Systems;
using Content.Shared._Funkystation.CCVar;
using Content.Shared.Access.Systems;
using Content.Shared.CCVar;
using Content.Shared.Database;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.GameTicking;
using Content.Shared.Localizations;
using Content.Shared.RoundEnd;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Events;
using Content.Shared.Shuttles.Systems;
using Content.Shared.Tag;
using Content.Shared.Tiles;
using Robust.Server.GameObjects;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server._Funkystation.Shuttles.Systems; //defines the name of the class if it gets used via 'using' (see above for examples)

public sealed partial class TraderShuttleSystem : EntitySystem
{
    /*
     * Handles the trader shuttle spawn and keeps track of some key shared values
     */

    [Dependency] private IAdminLogManager _logger = default!;
    [Dependency] private IAdminManager _admin = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedMapSystem _mapSystem = default!;
    [Dependency] private AccessReaderSystem _reader = default!;
    [Dependency] private ChatSystem _chatSystem = default!;
    [Dependency] private CommunicationsConsoleSystem _commsConsole = default!;
    [Dependency] private DeviceNetworkSystem _deviceNetworkSystem = default!;
    [Dependency] private DockingSystem _dock = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private IdCardSystem _idSystem = default!;
    [Dependency] private NavMapSystem _navMap = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private MetaDataSystem _metaData = default!;
    [Dependency] private RoundEndSystem _roundEnd = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private ShuttleSystem _shuttle = default!;
    [Dependency] private StationSystem _station = default!;
    [Dependency] private TransformSystem _transformSystem = default!;
    [Dependency] private UserInterfaceSystem _uiSystem = default!;
    [Dependency] private IConfigurationManager _cfg = null!; // funky - pa announcements cvar
    [Dependency] private AnnouncerManager _announcer = default!; // Macrocosm edit

    private const float ShuttleSpawnBuffer = 1f; //used as a buffer when registering the size value of the shuttle. Adding 1 acts as a small guard rail against unintended collisions when spawning. 

    private bool _traderShuttleEnabled; //used to check if traders are on via the cvar

    public override void Initialize() //Initializing the system
    {
        base.Initialize();

        _traderShuttlesEnabled = ConfigManager.GetCVar(CCVars.TraderShuttlesEnabled);
        // Don't immediately invoke as roundstart will just handle it. MAKE SURE TO HAVE THIS HAPPEN IF TRADERS ARE ON. WILL CREATE THIS SYSTEM
        Subs.CVar(ConfigManager, CCVars.TraderShuttlesEnabled, SetTraderShuttlesEnabled);

        // make any object of this class listen for these events that won't be coming from over the network (server side in this case because we're in content.server)
        SubscribeLocalEvent<RoundStartingEvent>(OnRoundStart); //listens for the round starting..
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundCleanup); //listens to check for the round restarting in order to stop/reset some things
        SubscribeLocalEvent<MapComponent, StationPostInitEvent>(OnStationStartup);

        SubscribeLocalEvent<TraderShuttleComponent, TraderDamagedEvent>(OnTraderDamaged);//raised if key trader shuttle infrastructure is damaged
        SubscribeLocalEvent<TraderShuttleComponent, TraderKilledEvent>(OnTraderKilled);//raised if the cockpit gets killed
        SubscribeLocalEvent<TraderShuttleComponent, TraderDepartureEvent>(OnTraderDeparture);//traders leaving can have consequences for reputation. must contain the rep loss if any 
        SubscribeLocalEvent<TraderShuttleComponent, TraderArrivalEvent>(OnTraderArrival);
        // make any object of this class listen for these events coming from over the network (so from a client in this case)
        SubscribeNetworkEvent<TraderShuttlesRequestPositionMessage>(OnTraderShuttlesRequestPosition); //for debugging. returns all trader shuttles and their position
        //need network events for being told about purchases, bounty completions

    }

    private void OnRoundStart(RoundStartingEvent ev)
    {
        //generate a table of prices for all items that can be bought, along with an attached multiplier (price fluctuation)
        //randomly modify all multipliers slightly
        //create reputation and have it start at the normal medium value (0) with a small random modifier
        //create and start time counter for spawning next trader shuttle (5 minutes - rep (in seconds))
    }
    
    private void OnRoundCleanup(RoundRestartCleanupEvent ev)
    {
        //stop the counter for trader spawn
    }

    private void OnStationStartup(Entity<MapComponent> station, StationPostInitEvent ev)
    {
        StartTraderShuttleSpawn(station);
    }

    private void OnTraderDamaged(TraderShuttleComponent traderID, TraderDamagedEvent ev)
    {
        //lowers rep by 60 (value to be tweaked)
        //the message sent to the station should be done from the cockpit so theres no need to do it from this system 

    }

    private void OnTraderKilled(TraderShuttleComponent traderID, TraderKilledEvent ev)
    {
        //lowers rep by 120 (value to be tweaked)
        //the message sent to the station should be done from the cockpit so theres no need to do it from this system 
        //the trading terminal must be disabled when this happens, needs to be relayed from this system since the cockpit doesnt know its gridID(?)

    }


    /// <summary>
    ///     Attempts to get the EntityUid of every existing trader shuttle. can be used for debugging or other reasons. can return an empty list!
    /// </summary>
    public List<EntityUid> GetTraderShuttles()
    {
        List<EntityUid> shuttleList = new List<EntityUid>();//the list of trader shuttle entity IDs to be returned
        var allEntities = AllEntityQuery<TraderShuttleComponent>(); //putting the result of allentityquery into a var for better legibility
        while (allEntities.MoveNext(out var entityUid, out _)) //moving through the list generated by allentityquery, pulling out the entityUid of each shuttle but not their component which we can ignore 
        {
            shuttleList.Add(entityUid); //iteratively adding each uid to our return list 
        }
        return shuttleList; //providing the list of uids as a return. can be empty!
    }

    /// <summary>
    ///     Runs every tick, allows for updating things such as rep and prices in real time
    /// </summary>
    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_ticker.RunLevel != GameRunLevel.PreRoundLobby)// Don't handle any of this logic if in lobby
            //UpdateEmergencyConsole(frameTime); 
            //TODO: make this update other things instead
    }

    /// <summary>
    ///     Handles deleting the trader shuttle once it enters FTL (leaving the station)
    /// </summary>
    //TODO: check arrivals shuttle to see how it leaves players behind
    private void OnTraderFTL(EntityUid uid, TraderShuttleComponent component, ref FTLStartedEvent args)
    {
        //TODO: figure out how to safely delete a grid and its components.
    }

    /// <summary>
    /// Calculates the countdown until a trader shuttle leaves (Estimated Time of Departure) and sends it to the corresponding ETDscreen
    /// </summary>
    private void StartTraderETD()
    {
        int stayDuration = 900; //the default stay duration for a trader shuttle is 15 minutes (900 seconds). It can change based on some factors.

        // Make the trader shuttle wait 5 minutes longer if it is desperate
        if (true) //TODO: make this check if the trader is desperate
        {
            stayDuration += 300;
        }

        //TODO: make this raise an event for the shuttle's ETD screen to catch and use the number from to start counting down
    }

    //TODO: add a check for number of shuttles existing. Cannot spawn if 3 are in existence. If could not spawn, temporarily use spawn timer of 1 minute. If spawned successfully, use the rep spawn timer.
    private void StartTraderShuttleSpawn(Entity<MapComponent> station)
    {
        if (!tryComp(station.comp1)) //check that the station grid exists, otherwise exit 
            return;

        if (!_traderShuttlesEnabled) //make sure traders are on, otherwise exit
            return;

        //TODO: make max shuttle count a per-station value that's defined in its yaml then make this if check for it instead of default 3
        if (GetTraderShuttles().Count >= 3)//checking how many trader shuttles are in existence, if 3 or more exit and set respawn timer to 1 minute (check again in 1 minute) 
        {
            //TODO: switch to 1 minute spawn timer
            return;
        }

        // Load trader shuttle
        String shuttlePath = "/Maps/_Funkystation/Shuttles/Traders/default.yml"; //TODO: randomize path for randomized shuttle types 
        if (!_loader.TryLoadGrid(ent.MapId, //load into the active station map
            shuttlePath, //use the trader shuttle type we chose
            out var shuttle, //a new shuttle entity is created, this is the corresponding variable
            offset: new Vector2(500f + ent.ShuttleIndex, 0f))) //an offset is required so the shuttle doesnt spawn into the map. this is an arbitrary value plus the shuttleindex of the station
            //TODO: look at other grid spawners like the magnet one to see how they make this offset work for multiple grids 
        {
            Log.Error($"Unable to spawn trader shuttle {shuttlePath} for {ToPrettyString(ent)}"); //if the trader shuttle could not be loaded successfully, log an error and exit
            return;
        }

        ent.Comp2.ShuttleIndex += Comp<MapGridComponent>(shuttle.Value).LocalAABB.Width + ShuttleSpawnBuffer; //this might be the code which determines available spawn/FTLable space

        // Update indices for all centcomm comps pointing to same map
        var query = AllEntityQuery<StationCentcommComponent>();

        while (query.MoveNext(out var comp))
        {
            if (comp == ent.Comp2 || comp.MapEntity != ent.Comp2.MapEntity)
                continue;

            comp.ShuttleIndex = ent.Comp2.ShuttleIndex;
        }

        EnsureComp<ProtectedGridComponent>(shuttle.Value);
        EnsureComp<PreventPilotComponent>(shuttle.Value);
        EnsureComp<EmergencyShuttleComponent>(shuttle.Value);

        Log.Info($"Added trader shuttle {ToPrettyString(shuttle)} for station {ToPrettyString(ent)}");
    }

}
