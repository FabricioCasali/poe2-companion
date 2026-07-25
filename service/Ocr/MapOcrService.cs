using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using PoeCompanion.Service.Narration;
using static PoeCompanion.Service.Ocr.NativeMethods;

namespace PoeCompanion.Service.Ocr;

/// <summary>
/// On-demand map OCR. While Path of Exile 2 is the foreground window, watches the Tab key
/// PASSIVELY (never swallows it) and, on each press, grabs the top-right map-info region and OCRs
/// it — after a short delay so the panel has rendered, and debounced so a held/mashed Tab can't
/// flood the engine. The reading is pushed to every overlay socket over the same NarrationHub the
/// area-guide uses ({"type":"map-ocr", ...}).
/// </summary>
public sealed partial class MapOcrService(
    IOptions<CompanionOptions> options, NarrationHub hub, ILogger<MapOcrService> logger) : BackgroundService
{
    private readonly CompanionOptions _opts = options.Value;
    private ScreenOcr? _ocr;
    private int _capturing; // 0/1 guard so overlapping captures are dropped, not queued

    private static readonly string DebugDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "poe2-companion", "ocr");

    [GeneratedRegex("pathofexile", RegexOptions.IgnoreCase)]
    private static partial Regex GameProcess();

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!_opts.OcrEnabled) { logger.LogInformation("Map OCR desligado (OcrEnabled=false)."); return; }

        _ocr = new ScreenOcr(_opts.OcrLanguage);
        if (!_ocr.Available)
        {
            logger.LogWarning("Map OCR indisponível: nenhum pacote de idioma de OCR no Windows. " +
                "Instale um em Configurações → Idiomas → Recursos de idioma → OCR.");
            return;
        }

        logger.LogInformation("Map OCR ativo — idioma do engine: {Lang} (instalados: {All}). " +
            "Região {L:0.00},{T:0.00}–{R:0.00},{B:0.00}, {S}x. Debug em {Dir}",
            _ocr.Language, string.Join(", ", ScreenOcr.AvailableLanguages),
            _opts.OcrRegionLeft, _opts.OcrRegionTop, _opts.OcrRegionRight, _opts.OcrRegionBottom, _opts.OcrScale,
            DebugDir);

        bool prevTab = false;
        var lastCapture = DateTime.MinValue;

        // Cache do "é o jogo?": resolver o nome do processo (abre handle) só quando a janela em foco
        // muda — não a cada tick do poll. O foreground raramente muda entre um tick e outro.
        IntPtr lastFg = IntPtr.Zero;
        bool lastIsGame = false;

        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(_opts.OcrPollMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }

            var fg = GetForegroundWindow();
            bool isGame;
            if (fg == lastFg) isGame = lastIsGame;
            else { lastFg = fg; isGame = lastIsGame = fg != IntPtr.Zero && GameProcess().IsMatch(ProcessNameOf(fg)); }
            if (!isGame) { prevTab = false; continue; }

            bool tab = IsTabDown();
            bool rising = tab && !prevTab;
            prevTab = tab;
            if (!rising) continue;

            var now = DateTime.UtcNow;
            if ((now - lastCapture).TotalMilliseconds < _opts.OcrDebounceMs) continue;
            lastCapture = now;

            // Fire-and-forget so the key poll stays responsive; the guard drops overlaps.
            _ = CaptureAndPublishAsync(fg, ct);
        }
    }

    private async Task CaptureAndPublishAsync(IntPtr hWnd, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _capturing, 1, 0) != 0) return;
        try
        {
            // Let the map panel animate/render in before we grab the frame.
            await Task.Delay(_opts.OcrTabDelayMs, ct).ConfigureAwait(false);

            // Re-confirm the game is still frontmost (player may have released/alt-tabbed).
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || !GameProcess().IsMatch(ProcessNameOf(fg))) return;

            var pngPath = Path.Combine(DebugDir, "last.png");
            var reading = await _ocr!.ReadRegionAsync(fg, _opts.OcrRegionLeft, _opts.OcrRegionTop,
                _opts.OcrRegionRight, _opts.OcrRegionBottom, _opts.OcrScale, pngPath).ConfigureAwait(false);
            if (reading is null) return; // nada legível na região → ignora, sem barulho

            // Dump do texto em UTF-8 (fonte da verdade dos acentos, sem console/socket no meio).
            try { await File.WriteAllTextAsync(Path.Combine(DebugDir, "last.txt"), reading.Text,
                new System.Text.UTF8Encoding(false), ct).ConfigureAwait(false); } catch { }

            logger.LogInformation("Map OCR: {Count} linha(s) — {First}", reading.Lines.Count,
                reading.Lines.Count > 0 ? reading.Lines[0] : "");

            await hub.PublishAsync(new
            {
                type = "map-ocr",
                text = reading.Text,
                lines = reading.Lines,
                ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { logger.LogDebug(ex, "Map OCR falhou nesta captura."); }
        finally { Interlocked.Exchange(ref _capturing, 0); }
    }
}
