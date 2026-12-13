using Opc.Ua;
using Opc.Ua.Server;

namespace FabrikaVerimlilik.PlcSimulator;

/// <summary>Bir üretim hattının makinesi: çalışırken sayaç artar, ara sıra bir nedenle durur.</summary>
public sealed class LineSimulator(string code, int unitsPerMinute)
{
    private static readonly string[] Reasons = { "", "Kalıp sıkışması", "Malzeme bekleme", "Sensör arızası", "Hidrolik basınç düşük", "Konveyör arızası" };

    private double _fraction;
    private TimeSpan _stopLeft;
    private bool _manualStop;

    public string Code { get; } = code;
    public bool Running { get; private set; } = true;
    public long ProducedCount { get; private set; } = 1000 + Random.Shared.Next(0, 500);
    public int StopReason { get; private set; }

    /// <summary>Bir saniyelik ilerleme; durum değiştiyse ekrana yazılacak mesajı döndürür.</summary>
    public string? Step(TimeSpan tick, bool fast, Random random)
    {
        if (Running)
        {
            _fraction += unitsPerMinute * tick.TotalMinutes;
            var whole = (long)_fraction;
            ProducedCount += whole;
            _fraction -= whole;

            // Demo modunda ortalama ~2 dakikada, normal modda ~10 dakikada bir hat başına duruş.
            var chance = fast ? 1.0 / 120 : 1.0 / 600;
            if (random.NextDouble() < chance)
            {
                var seconds = fast ? random.Next(20, 50) : random.Next(60, 240);
                return Stop(random.Next(1, Reasons.Length), TimeSpan.FromSeconds(seconds), manual: false);
            }
            return null;
        }

        if (_manualStop)
            return null;
        _stopLeft -= tick;
        return _stopLeft <= TimeSpan.Zero ? Start() : null;
    }

    /// <summary>Pilot koşucusu: durumu dışarıdan yazar.</summary>
    public void Set(bool running, long producedCount, int stopReason) =>
        (Running, ProducedCount, StopReason) = (running, producedCount, stopReason);

    /// <summary>Klavyeden: çalışıyorsa durdurur (elle başlatılana kadar), duruyorsa çalıştırır.</summary>
    public string Toggle(Random random) =>
        Running ? Stop(random.Next(1, Reasons.Length), TimeSpan.Zero, manual: true) : Start();

    private string Stop(int reason, TimeSpan duration, bool manual)
    {
        Running = false;
        StopReason = reason;
        _stopLeft = duration;
        _manualStop = manual;
        var how = manual ? "tekrar başlatmak için tuşa basın" : $"yaklaşık {duration.TotalSeconds:0} sn";
        return $"{Code} DURDU     neden: {Reasons[reason]} ({how})";
    }

    private string Start()
    {
        Running = true;
        StopReason = 0;
        _manualStop = false;
        return $"{Code} çalışıyor  sayaç: {ProducedCount:N0}";
    }
}


/// <summary>OPC UA sunucusu: standart sunucu + hat sinyallerini yayınlayan düğüm yöneticisi.</summary>
public sealed class SimulatorServer : StandardServer, IAsyncNodeManagerFactory
{
    private readonly IReadOnlyList<LineSimulator> _lines;
    private readonly string? _user;
    private readonly string? _password;

    public SimulatorServer(IReadOnlyList<LineSimulator> lines, ITelemetryContext telemetry,
        string? user = null, string? password = null) : base(telemetry)
    {
        (_lines, _user, _password) = (lines, user, password);
        AddNodeManager(this);
    }

    public SimulatorNodeManager? NodeManager { get; private set; }

    public ArrayOf<string> NamespacesUris => new[] { SimulatorNodeManager.NamespaceUri };

    public ValueTask<IAsyncNodeManager> CreateAsync(IServerInternal server, ApplicationConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        NodeManager = new SimulatorNodeManager(server, configuration, _lines);
        return ValueTask.FromResult<IAsyncNodeManager>(NodeManager);
    }

    protected override void OnServerStarted(IServerInternal server)
    {
        base.OnServerStarted(server);
        // Kullanıcı adı/şifre denetimi; anonim giriş sunucunun varsayılan davranışında kalır.
        server.IdentityRegistry.RegisterDefaultAuthenticators((token, _) =>
            _user is not null && token.UserName == _user
                && System.Text.Encoding.UTF8.GetString(token.DecryptedPassword ?? []) == _password
                ? ValueTask.FromResult<IUserIdentity>(new UserIdentity(token))
                : throw new ServiceResultException(StatusCodes.BadUserAccessDenied), null, null);
    }
}

/// <summary>Objects / Lines / HAT-01 ... altında her hat için Running, ProducedCount, StopReason değişkenleri.</summary>
public sealed class SimulatorNodeManager(IServerInternal server, ApplicationConfiguration configuration,
    IReadOnlyList<LineSimulator> lines) : AsyncCustomNodeManager(server, configuration, NamespaceUri)
{
    public const string NamespaceUri = "urn:FabrikaVerimlilik:PlcSimulator";

    private readonly Lock _lock = new();
    private readonly Dictionary<string, BaseDataVariableState> _variables = new();

    public override async ValueTask CreateAddressSpaceAsync(IDictionary<NodeId, IList<IReference>> externalReferences,
        CancellationToken cancellationToken = default)
    {
        if (!externalReferences.TryGetValue(ObjectIds.ObjectsFolder, out var references))
            externalReferences[ObjectIds.ObjectsFolder] = references = new List<IReference>();

        var root = Folder(null, "Lines");
        root.AddReference(ReferenceTypeIds.Organizes, true, ObjectIds.ObjectsFolder);
        references.Add(new NodeStateReference(ReferenceTypeIds.Organizes, false, root.NodeId));

        lock (_lock)
        {
            foreach (var line in lines)
            {
                var folder = Folder(root, line.Code);
                Variable(folder, $"{line.Code}.Running", "Running", DataTypeIds.Boolean, line.Running);
                Variable(folder, $"{line.Code}.ProducedCount", "ProducedCount", DataTypeIds.Int64, line.ProducedCount);
                Variable(folder, $"{line.Code}.StopReason", "StopReason", DataTypeIds.Int32, line.StopReason);
            }
        }

        await AddPredefinedNodeAsync(root, cancellationToken);
    }

    /// <summary>Simülasyonun son değerlerini OPC UA değişkenlerine yazar.</summary>
    public void Publish(IEnumerable<LineSimulator> lines, DateTime? sourceUtc = null)
    {
        lock (_lock)
        {
            foreach (var line in lines)
            {
                var at = sourceUtc ?? DateTime.UtcNow;
                Set($"{line.Code}.Running", line.Running, at);
                Set($"{line.Code}.ProducedCount", line.ProducedCount, at);
                Set($"{line.Code}.StopReason", line.StopReason, at);
            }
        }
    }

    private void Set(string id, Variant value, DateTime sourceUtc)
    {
        if (!_variables.TryGetValue(id, out var variable) || variable.Value == value)
            return;
        variable.Value = value;
        variable.Timestamp = sourceUtc;
        variable.ClearChangeMasks(SystemContext, false);
    }

    private FolderState Folder(NodeState? parent, string name)
    {
        var folder = new FolderState(parent)
        {
            SymbolicName = name,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
            TypeDefinitionId = ObjectTypeIds.FolderType,
            NodeId = new NodeId(name, NamespaceIndex),
            BrowseName = new QualifiedName(name, NamespaceIndex),
            DisplayName = new LocalizedText(name),
            WriteMask = AttributeWriteMask.None,
            UserWriteMask = AttributeWriteMask.None,
            EventNotifier = EventNotifiers.None
        };
        parent?.AddChild(folder);
        return folder;
    }

    private void Variable(NodeState parent, string id, string name, NodeId dataType, Variant value)
    {
        var variable = new BaseDataVariableState(parent)
        {
            SymbolicName = name,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
            TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
            NodeId = new NodeId(id, NamespaceIndex),
            BrowseName = new QualifiedName(name, NamespaceIndex),
            DisplayName = new LocalizedText(name),
            DataType = dataType,
            ValueRank = ValueRanks.Scalar,
            AccessLevel = AccessLevels.CurrentRead,
            UserAccessLevel = AccessLevels.CurrentRead,
            Historizing = false,
            Value = value,
            StatusCode = StatusCodes.Good,
            Timestamp = DateTime.UtcNow
        };
        parent.AddChild(variable);
        _variables[id] = variable;
    }
}
