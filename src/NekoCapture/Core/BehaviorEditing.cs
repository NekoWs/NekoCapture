using System.Text.Json;

namespace NekoCapture.Core;

/// <summary>当前方案中行为的引用、调用关系和副本。</summary>
internal sealed class BehaviorEditing
{
    private readonly GestureConfig _config;
    private readonly Dictionary<string, BehaviorNode> _nodes;
    private readonly Dictionary<string, HashSet<string>> _owners = new();

    private readonly HashSet<string> _shared = new();
    private readonly Dictionary<string, HashSet<GestureBindingDto>> _redirects = new();

    /// <summary>为每个动作记录直接拥有它的入口，调用目标仍由自己的入口管理。</summary>
    /// <param name="config">待编辑的方案。</param>
    internal BehaviorEditing(GestureConfig config)
    {
        _config = config;
        _nodes = config.Graph.Nodes.GroupBy(node => node.Id).ToDictionary(group => group.Key, group => group.First());
        foreach (var flow in config.Graph.Flows)
        {
            var pending = new Stack<string>(flow.Steps);
            while (pending.TryPop(out string? id))
            {
                if (!_nodes.TryGetValue(id, out var node)) continue;
                if (!_owners.TryGetValue(id, out var owners)) _owners[id] = owners = new();
                if (!owners.Add(flow.Id)) continue;
                foreach (var steps in node.Branches.Values)
                    foreach (string child in steps) pending.Push(child);
            }
        }

        var seen = new HashSet<string>();
        var shared = new Stack<string>();
        foreach (string id in config.Graph.Flows.SelectMany(flow => flow.Steps)
            .Concat(_nodes.Values.Where(node => _owners.ContainsKey(node.Id)).SelectMany(node => node.Branches.Values).SelectMany(list => list)))
            if (!seen.Add(id)) shared.Push(id);
        while (shared.TryPop(out string? id))
            if (_shared.Add(id) && _nodes.TryGetValue(id, out var node))
                foreach (var children in node.Branches.Values)
                    foreach (string child in children) shared.Push(child);

        // 触发暂时切换调用目标时，旧目标上的单独设置仍可保留，只有实际可到达的调用才占用入口。
        foreach (var binding in config.Bindings)
        {
            if (!binding.Overrides.Values.Any(values => values.ContainsKey(nameof(BehaviorNode.TargetId)))) continue;
            var effective = config.BindingGraph(binding);
            foreach (var call in BehaviorParameters.Reachable(effective, binding.EntryId))
            {
                if (call.Action != GestureActions.CallBehavior || call.TargetId.Length == 0 ||
                    !binding.Overrides.TryGetValue(call.Id, out var overrides) ||
                    !overrides.TryGetValue(nameof(BehaviorNode.TargetId), out var value) ||
                    value.ValueKind != JsonValueKind.String || value.GetString() != call.TargetId) continue;
                if (!_redirects.TryGetValue(call.TargetId, out var bindings)) _redirects[call.TargetId] = bindings = new();
                bindings.Add(binding);
            }
        }
    }

    /// <summary>判断该步骤是否经由多个位置引用，包括复用动作的后续步骤。</summary>
    /// <param name="id">动作节点标识。</param>
    /// <returns>修改会同时作用于多个位置时为真。</returns>
    internal bool SharedStep(string id) => _shared.Contains(id);

    /// <summary>定位直接绑定和把调用目标单独设为此行为的触发。</summary>
    /// <param name="flowId">行为标识。</param>
    /// <returns>编辑或删除时需要提示的触发。</returns>
    internal IEnumerable<GestureBindingDto> Users(string flowId) => _config.Bindings.Where(binding =>
        binding.EntryId == flowId || _redirects.TryGetValue(flowId, out var redirects) && redirects.Contains(binding));

    /// <summary>读取直接调用指定行为的其他入口。</summary>
    /// <param name="flowId">被调用的行为标识。</param>
    /// <returns>按方案顺序去重的调用入口。</returns>
    internal IEnumerable<BehaviorFlow> Callers(string flowId)
    {
        var ids = new HashSet<string>();
        foreach (var node in _nodes.Values)
            if (node.Action == GestureActions.CallBehavior && node.TargetId == flowId && _owners.TryGetValue(node.Id, out var owners))
                ids.UnionWith(owners);
        return _config.Graph.Flows.Where(flow => flow.Id != flowId && ids.Contains(flow.Id));
    }

    /// <summary>排除会直接或间接调用自身的目标，包含多入口共用的节点。</summary>
    /// <param name="node">当前调用步骤。</param>
    /// <returns>不能作为此步骤目标的入口标识。</returns>
    internal HashSet<string> CircularTargets(BehaviorNode node)
    {
        var blocked = new HashSet<string>();
        if (!_owners.TryGetValue(node.Id, out var owners)) return blocked;
        var pending = new Stack<string>(owners);
        while (pending.TryPop(out string? id))
        {
            if (!blocked.Add(id)) continue;
            foreach (var caller in Callers(id)) pending.Push(caller.Id);
        }
        return blocked;
    }

    /// <summary>复制入口及其子列表。每个节点只复制一次，行为调用继续指向共享入口。</summary>
    /// <param name="source">原行为。</param>
    /// <param name="binding">可选的独立使用者，重定向其入口与单独设置。</param>
    /// <returns>新行为。超出容量或来源无效时不写入。</returns>
    internal BehaviorFlow? Duplicate(BehaviorFlow source, GestureBindingDto? binding = null)
    {
        var graph = _config.Graph;
        if (graph.Flows.Count >= BehaviorGraph.MaxFlows || !graph.Flows.Contains(source)
            || binding != null && binding.EntryId != source.Id || !graph.IsValid(source.Id)) return null;
        var copies = _owners.Where(pair => pair.Value.Contains(source.Id))
            .ToDictionary(pair => pair.Key, pair => _nodes[pair.Key].Snapshot());
        if (graph.Nodes.Count + copies.Count > BehaviorGraph.MaxNodes) return null;
        foreach (var copy in copies.Values) copy.Id = Guid.NewGuid().ToString("N");
        foreach (var copy in copies.Values)
            foreach (var list in copy.Branches.Values)
                for (int i = 0; i < list.Count; i++) list[i] = copies[list[i]].Id;
        string name = Loc.F(K.Behaviors.CopyName, _config.FlowName(source));
        string unique = _config.UniqueFlowName(name);
        var flow = new BehaviorFlow { Name = unique, Steps = source.Steps.Select(id => copies[id].Id).ToList() };
        graph.Nodes.AddRange(copies.Values);
        graph.Flows.Add(flow);
        if (binding != null)
        {
            binding.EntryId = flow.Id;
            foreach (var (id, copy) in copies)
                if (binding.Overrides.Remove(id, out var values)) binding.Overrides[copy.Id] = values;
        }
        return flow;
    }
}
