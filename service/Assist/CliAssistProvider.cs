using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using PoeCompanion.Service.Llm;
using PoeCompanion.Service.Usage;

namespace PoeCompanion.Service.Assist;

/// <summary>MCP wiring for the CLI assist provider.</summary>
/// <param name="ConfigPath">Path to the .mcp.json that launches pob_mcp.</param>
/// <param name="Server">MCP server name in that config (for --allowedTools).</param>
public sealed record McpSettings(string ConfigPath, string Server);

/// <summary>
/// Drives the local <c>claude</c> CLI as an agentic coach: same headless/subscription
/// invocation as the Lore provider, plus <c>--mcp-config</c> so the model can call the
/// pob_mcp tools (import the build, calc stats, optimize) and ground its advice.
///
/// Tools are pre-approved headlessly with <c>--allowedTools mcp__&lt;server&gt;</c> so the
/// run doesn't block on a permission prompt. Text streams as it's generated; each tool
/// call surfaces as an <see cref="AssistEventKind.Tool"/> event for live UI status.
///
/// With <paramref name="mcp"/> null the MCP wiring is skipped entirely — a plain streaming
/// run with the same resume/session machinery. The Story narration reuses it that way (no
/// PoB tools, just prose that continues the character's saga session).
///
/// For production this whole class is replaced by an API-key provider behind
/// <see cref="IAssistProvider"/> — the pob_mcp server and prompt stay identical.
/// </summary>
public sealed class CliAssistProvider(McpSettings? mcp, string executable = "claude", UsageStore? usage = null, string source = "assist") : IAssistProvider
{
    public async IAsyncEnumerable<AssistEvent> StreamAsync(
        AssistPrompt prompt, string model, string? resumeSessionId, string? usageSource = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var resuming = !string.IsNullOrWhiteSpace(resumeSessionId);
        // On resume the session already holds the system prompt + imported build; we only
        // send the new question. On a fresh run, system + context go into a temp file.
        string? sysFile = null;
        if (!resuming)
        {
            sysFile = Path.Combine(Path.GetTempPath(), $"poe-assist-{Guid.NewGuid():N}.txt");
            await File.WriteAllTextAsync(sysFile, prompt.System + "\n\n" + prompt.Context, ct)
                .ConfigureAwait(false);
        }

        // Neutral working dir so the CLI doesn't pull in this repo's CLAUDE.md / skills.
        var psi = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add(prompt.Question);
        psi.ArgumentList.Add("--output-format");
        psi.ArgumentList.Add("stream-json");
        psi.ArgumentList.Add("--include-partial-messages");
        psi.ArgumentList.Add("--verbose");
        psi.ArgumentList.Add("--disable-slash-commands");
        psi.ArgumentList.Add("--model");
        psi.ArgumentList.Add(model);
        if (resuming)
        {
            psi.ArgumentList.Add("--resume");
            psi.ArgumentList.Add(resumeSessionId!);
        }
        else
        {
            psi.ArgumentList.Add("--system-prompt-file");
            psi.ArgumentList.Add(sysFile!);
        }
        // Load ONLY our pob_mcp server, and pre-approve its tools so the headless run
        // doesn't stall on a permission prompt. Skipped for narration (mcp == null): no tools.
        if (mcp is not null)
        {
            psi.ArgumentList.Add("--mcp-config");
            psi.ArgumentList.Add(mcp.ConfigPath);
            psi.ArgumentList.Add("--strict-mcp-config");
            psi.ArgumentList.Add("--allowedTools");
            psi.ArgumentList.Add($"mcp__{mcp.Server}");
        }
        // Force subscription auth during dev: an inherited key would meter usage.
        psi.Environment.Remove("ANTHROPIC_API_KEY");

        try
        {
            using var process = new Process { StartInfo = psi };
            try
            {
                process.Start();
            }
            catch (Exception ex)
            {
                throw new LlmException($"não consegui iniciar '{executable}': {ex.Message}. " +
                                       "Confirme que o Claude Code está no PATH e logado (claude auth status).");
            }

            // O consumidor pode abandonar o stream sem cancelar ct (ex.: o socket caiu no meio da
            // resposta): o iterador é disposto e cai no finally abaixo. Dispose NÃO encerra o
            // processo — sem matar, o `claude` (e sua subárvore MCP) vira zumbi. TryKill no-op se já saiu.
            try
            {
            process.StandardInput.Close();

            var stderr = new StringBuilder();
            var stderrTask = DrainStderrAsync(process, stderr, ct);

            var sawPartial = false;
            string? errorMsg = null;
            string? lastSession = null;

            // Timeout de INATIVIDADE (não total): tolera um run longo que segue produzindo linhas,
            // mas mata se o CLI travar sem saída nenhuma por esse tempo (senão o socket ficaria preso).
            const int idleSeconds = 180;
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);

            while (true)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(idleSeconds)); // reinicia a janela a cada leitura
                string? line;
                try
                {
                    line = await process.StandardOutput.ReadLineAsync(idle.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Sem nenhuma saída por idleSeconds → travou. O finally abaixo mata o processo.
                    throw new LlmException($"a resposta travou (sem saída por {idleSeconds}s) — tente de novo.");
                }
                catch (OperationCanceledException) { throw; } // shutdown / cancelamento real
                if (line is null) break;
                if (line.Length == 0) continue;

                var parsed = StreamJson.Parse(line);
                if (parsed.SessionId is not null && parsed.SessionId != lastSession)
                {
                    lastSession = parsed.SessionId;
                    yield return new AssistEvent(AssistEventKind.Session, parsed.SessionId);
                }
                if (parsed.HasUsage) usage?.Record(usageSource ?? source, parsed.InputTokens, parsed.OutputTokens, parsed.CacheCreation, parsed.CacheRead, parsed.CostUsd);
                if (parsed.IsError) { errorMsg ??= parsed.Error; continue; }

                if (parsed.Source == TextSource.Delta)
                {
                    sawPartial = true;
                    foreach (var t in parsed.Texts) yield return new AssistEvent(AssistEventKind.Text, t);
                }
                else if (parsed.Source == TextSource.Assistant)
                {
                    // Fallback when partial messages aren't emitted: whole message + its tools.
                    if (!sawPartial)
                    {
                        foreach (var t in parsed.Texts) yield return new AssistEvent(AssistEventKind.Text, t);
                        foreach (var tool in parsed.Tools) yield return new AssistEvent(AssistEventKind.Tool, tool);
                    }
                }
                else if (parsed.Tools.Count > 0)
                {
                    // Live tool activity from a partial content_block_start.
                    sawPartial = true;
                    foreach (var tool in parsed.Tools) yield return new AssistEvent(AssistEventKind.Tool, tool);
                }
            }

            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            await stderrTask.ConfigureAwait(false);

            if (errorMsg is not null)
                throw new LlmException($"claude retornou erro: {errorMsg}");
            if (process.ExitCode != 0)
            {
                var tail = stderr.ToString();
                if (tail.Length > 400) tail = tail[^400..];
                throw new LlmException($"claude saiu com código {process.ExitCode}. {tail}".Trim());
            }
            }
            finally
            {
                TryKill(process);
            }
        }
        finally
        {
            if (sysFile is not null)
                try { File.Delete(sysFile); } catch { /* best-effort cleanup */ }
        }
    }

    private static async Task DrainStderrAsync(Process process, StringBuilder sink, CancellationToken ct)
    {
        try
        {
            string? line;
            while ((line = await process.StandardError.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
                sink.AppendLine(line);
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch { /* already gone */ }
    }
}
