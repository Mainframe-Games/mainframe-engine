using MainframeEngine.UI.Rml;

namespace MainframeEngine;

/// <summary>
/// The dev overlay's Textures section (ADR 0302, texture streaming phase 1): resident texture memory against what streaming
/// would keep with this frame's mip requests, the largest textures (full, resident and requested size) and every terrain
/// layer's request; with streaming on (phase 2), the budget, its bias and the swaps under way. Collapsed by default; the renderer works out requests only while the section is shown and expanded.
/// </summary>
internal static class DevOverlayTextures
{
    private const string Rml = """
        <div data-if="has">
          <div class="dev-row"><span>Textures (streamable)</span><span class="v">{{count}} ({{streamable}})</span></div>
          <div class="dev-row"><span>Resident MiB</span><span class="v">{{residentMiB | format(1)}}</span></div>
          <div class="dev-row"><span>Streamable resident / streamed MiB</span><span class="v">{{streamableMiB | format(1)}} / {{streamedMiB | format(1)}}</span></div>
          <div class="dev-row"><span>Streamed total MiB</span><span class="v">{{totalMiB | format(1)}}</span></div>
          <div data-if="streaming">
            <div class="dev-row"><span>Streaming budget MiB (bias)</span><span class="v">{{budgetMiB | format(0)}} ({{bias}}){{overBudget ? ' over' : ''}}</span></div>
            <div class="dev-row"><span>In flight MiB, reads</span><span class="v">{{inFlightMiB | format(1)}}, {{reads}}</span></div>
          </div>
          <div class="dev-heading">Largest (size: resident, requested)</div>
          <div class="dev-row" data-for="t : textures"><span>{{t.name}} {{t.width}}x{{t.height}}</span><span class="v">{{t.resident}}, {{t.requested > 0 ? t.requested : '-'}} ({{t.mib | format(1)}} MiB)</span></div>
          <div class="dev-heading" data-if="layerCount > 0">Terrain layers (size: requested)</div>
          <div class="dev-row" data-for="l : layers"><span>{{l.name}}</span><span class="v">{{l.width}}: {{l.requested > 0 ? l.requested : '-'}}</span></div>
        </div>
        <div data-if="!has" class="dev-row"><span class="v">—</span></div>
        """;

    private static readonly RmlStructType<TextureReportRow> RowType = new RmlStructType<TextureReportRow>()
        .Member("name", static r => r.Name)
        .Member("width", static r => r.Width)
        .Member("height", static r => r.Height)
        .Member("resident", static r => r.Resident)
        .Member("requested", static r => r.Requested)
        .Member("mib", static r => r.MiB);

    public static void Add(DevOverlay overlay, DevOverlaySources sources)
    {
        var stats = new Stats();
        var panel = overlay.AddPanel("textures", "Textures", Rml, p => p.Model!
            .Bind("has", stats, static s => s.Has)
            .Bind("count", stats, static s => s.Report.Count)
            .Bind("streamable", stats, static s => s.Report.Streamable)
            .Bind("residentMiB", stats, static s => DevOverlaySources.Mib(s.Report.ResidentBytes))
            .Bind("streamableMiB", stats, static s => DevOverlaySources.Mib(s.Report.StreamableBytes))
            .Bind("streamedMiB", stats, static s => DevOverlaySources.Mib(s.StreamedOfStreamable))
            .Bind("totalMiB", stats, static s => DevOverlaySources.Mib(s.Report.StreamedBytes))
            .Bind("layerCount", stats, static s => s.Report.Layers.Count)
            .Bind("streaming", stats, static s => s.Streaming.StreamedTextures > 0)
            .Bind("budgetMiB", stats, static s => DevOverlaySources.Mib(s.Streaming.BudgetBytes))
            .Bind("bias", stats, static s => s.Streaming.BudgetBias)
            .Bind("overBudget", stats, static s => s.Streaming.OverBudget)
            .Bind("inFlightMiB", stats, static s => DevOverlaySources.Mib(s.Streaming.InFlightBytes))
            .Bind("reads", stats, static s => s.Streaming.PendingReads)
            .BindList("textures", stats.Report.Largest, RowType)
            .BindList("layers", stats.Report.Layers, RowType));
        panel.Expanded = false; // collapsed: requests are worked out only while someone looks

        void Update()
        {
            var want = overlay.Visible && panel.Expanded;
            if (sources.Servers.Render is { } render && render.TextureRequests != want)
                render.TextureRequests = want;
        }

        panel.ExpandedChanged += Update;
        overlay.VisibleChanged += Update;
        overlay.Refreshed += () =>
        {
            if (!panel.Expanded)
                return;
            Update(); // a render server registered after the panel was opened
            stats.Refresh(sources);
            panel.Model?.DirtyAll();
        };
    }

    private sealed class Stats
    {
        public bool Has;

        public TextureReport Report { get; } = new();

        public TextureStreamingStats Streaming;

        // What the streamable textures would keep: the streamed total less the unstreamable ones (kept whole).
        public ulong StreamedOfStreamable => Report.StreamedBytes - (Report.ResidentBytes - Report.StreamableBytes);

        public void Refresh(DevOverlaySources sources)
        {
            var render = sources.Servers.Render;
            Has = render is not null;
            if (render is null)
                return;
            render.CollectTextureReport(Report);
            Streaming = render.TextureStreamingStats;
        }
    }
}
