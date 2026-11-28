using Kvn.Masking;
using Kvn.Runtime;
namespace Kvn.Services;

/// Glue between a connect and the pure `Kvn.Masking` package (port of `application/masking_runtime.py`). Stored nodes are never edited: a connect gets a masked COPY of the selected node built from the current
/// settings, so turning masking off needs no re-import. "Подбор" runs one candidate at a time as an in-memory trial for one server: a crash in the middle of a run leaves the stored masking as it was.
public sealed class MaskingRuntime(Func<MaskingSettings> stored)
{
    sealed record Trial(string NodeId, MaskingOverride Override, string Title);
    Trial? _trial;
    public MaskingSettings Stored => stored();

    public void BeginTrial(string nodeId, MaskingOverride value, string title) => _trial = new Trial(nodeId, value, title);
    public void EndTrial() => _trial = null;
    public bool TrialRunning => _trial is not null;
    public string? TrialLogLine => _trial is null ? null : $"маскировка: подбор, вариант «{_trial.Title}»";

    /// Part of the transition signature while a trial runs, so each candidate really reconnects.
    public string? TrialSignature => _trial is null ? null : Codec.Encode(new MaskingSettings(true, MaskSet.None, new Dictionary<string, MaskingOverride> { [_trial.NodeId] = _trial.Override }))["overrides"]!.ToJsonString();

    /// What a connect runs with: the stored settings, with the trial's server replaced.
    public MaskingSettings Current { get { var s = stored(); return _trial is null ? s : s.WithTrial(_trial.NodeId, _trial.Override); } }

    /// A masked copy of the node (or the node itself when masking does nothing); the notes of the merge are appended to `notes`.
    public PlanNode Mask(PlanNode node, List<string>? notes = null) => Mask(node, Current, notes);
    public static PlanNode Mask(PlanNode node, MaskingSettings settings, List<string>? notes = null)
    {
        if (!settings.Enabled || node.Outbound.Count == 0) return node;
        var (outbound, nodeNotes) = Apply.ApplyServer(node.Outbound, settings, node.Id); notes?.AddRange(nodeNotes);
        return ReferenceEquals(outbound, node.Outbound) ? node : node with { Outbound = outbound };
    }

    /// The packet tricks a connect runs on this node's server socket, or null. Only the Xray core's TCP streams carry them, and only the methods the Windows front runs.
    public DesyncSection? DesyncOf(PlanNode node) => DesyncOf(node, Current);
    public static DesyncSection? DesyncOf(PlanNode node, MaskingSettings settings)
    {
        if (!settings.Enabled || node.Outbound.Count == 0) return null;
        var shape = Apply.ShapeOf(node.Outbound); if (shape is null || shape.Core != MaskCore.Xray || !shape.IsTcpStream) return null;
        var xray = Merge.Of(settings, node.Id, shape).Masking.Xray;
        return xray is { Enabled: true, Desync: { Enabled: true } d } && DesyncPlan.WindowsMethods.Contains(d.Method) ? d : null;
    }

    /// The compact connect-log line, or null when masking is off and did nothing.
    public static string? Describe(MaskingSettings settings, int changed, IEnumerable<string> notes) => Apply.LogLine(settings.Enabled, changed, notes);
}
