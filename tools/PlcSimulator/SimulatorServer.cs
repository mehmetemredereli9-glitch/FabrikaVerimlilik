#pragma warning disable CS0618 // OPC UA kütüphanesinin 1.5 hattındaki eski işaretli yardımcıları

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
public sealed class SimulatorServer(IReadOnlyList<LineSimulator> lines, string? user = null, string? password = null) : StandardServer
{
    public SimulatorNodeManager? NodeManager { get; private set; }

    protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration)
    {
        NodeManager = new SimulatorNodeManager(server, configuration, lines);
        return new MasterNodeManager(server, configuration, null, NodeManager);
    }

    protected override void OnServerStarted(IServerInternal server)
    {
        base.OnServerStarted(server);
        server.SessionManager.ImpersonateUser += (_, args) =>
        {
            if (args.NewIdentity is not UserNameIdentityToken token)
                return; // anonim: sunucunun varsayılan davranışı
            if (user is null || token.UserName != user
                || System.Text.Encoding.UTF8.GetString(token.DecryptedPassword ?? []) != password)
                throw new ServiceResultException(StatusCodes.BadUserAccessDenied);
            args.Identity = new UserIdentity(token);
        };
    }
}

/// <summary>Objects / Lines / HAT-01 ... altında her hat için Running, ProducedCount, StopReason değişkenleri.</summary>
public sealed class SimulatorNodeManager : CustomNodeManager2
{
    public const string NamespaceUri = "urn:FabrikaVerimlilik:PlcSimulator";

    private readonly IReadOnlyList<LineSimulator> _lines;
    private readonly Dictionary<string, BaseDataVariableState> _variables = new();

    public SimulatorNodeManager(IServerInternal server, ApplicationConfiguration configuration, IReadOnlyList<LineSimulator> lines)
        : base(server, configuration, NamespaceUri)
    {
        _lines = lines;
    }

    public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
    {
        lock (Lock)
        {
            if (!externalReferences.TryGetValue(ObjectIds.ObjectsFolder, out var references))
                externalReferences[ObjectIds.ObjectsFolder] = references = new List<IReference>();

            var root = Folder(null, "Lines");
            root.AddReference(ReferenceTypes.Organizes, true, ObjectIds.ObjectsFolder);
            references.Add(new NodeStateReference(ReferenceTypes.Organizes, false, root.NodeId));

            foreach (var line in _lines)
            {
                var folder = Folder(root, line.Code);
                Variable(folder, $"{line.Code}.Running", "Running", DataTypeIds.Boolean, line.Running);
                Variable(folder, $"{line.Code}.ProducedCount", "ProducedCount", DataTypeIds.Int64, line.ProducedCount);
                Variable(folder, $"{line.Code}.StopReason", "StopReason", DataTypeIds.Int32, line.StopReason);
            }

            AddPredefinedNode(SystemContext, root);
        }
    }

    /// <summary>Simülasyonun son değerlerini OPC UA değişkenlerine yazar.</summary>
    public void Publish(IEnumerable<LineSimulator> lines)
    {
        lock (Lock)
        {
            foreach (var line in lines)
            {
                Set($"{line.Code}.Running", line.Running);
                Set($"{line.Code}.ProducedCount", line.ProducedCount);
                Set($"{line.Code}.StopReason", line.StopReason);
            }
        }
    }

    private void Set(string id, object value)
    {
        if (!_variables.TryGetValue(id, out var variable) || Equals(variable.Value, value))
            return;
        variable.Value = value;
        variable.Timestamp = DateTime.UtcNow;
        variable.ClearChangeMasks(SystemContext, false);
    }

    private FolderState Folder(NodeState? parent, string name)
    {
        var folder = new FolderState(parent)
        {
            SymbolicName = name,
            ReferenceTypeId = ReferenceTypes.Organizes,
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

    private void Variable(NodeState parent, string id, string name, NodeId dataType, object value)
    {
        var variable = new BaseDataVariableState(parent)
        {
            SymbolicName = name,
            ReferenceTypeId = ReferenceTypes.Organizes,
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
