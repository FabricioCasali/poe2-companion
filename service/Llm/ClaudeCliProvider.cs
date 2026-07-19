using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using PoeCompanion.Service.Lore;
using PoeCompanion.Service.Usage;

namespace PoeCompanion.Service.Llm;

/// <summary>
/// Drives the local <c>claude</c> CLI in headless/print mode as the LLM backend.
///
/// Why the CLI and not the Agent SDK: the SDK requires a metered ANTHROPIC_API_KEY,
/// whereas <c>claude -p</c> uses the logged-in Claude Code subscription session —
/// which is what we have during development. For production this whole class is
/// replaced by an API-key provider behind <see cref="ILlmProvider"/>.
///
/// Invocation (verified against claude 2.1.x):
///   claude -p "&lt;question&gt;" --output-format stream-json --include-partial-messages
///          --verbose --disable-slash-commands --model &lt;model&gt;
///          --system-prompt-file &lt;tmp: system + context&gt;
///
/// stream-json emits newline-delimited JSON. We stream token deltas from
/// <c>stream_event / content_block_delta / text_delta</c> when partial messages are
/// on, and fall back to the whole <c>assistant</c> message text otherwise.
/// </summary>
public sealed class ClaudeCliProvider(string executable = "claude", UsageStore? usage = null) : ILlmProvider
{
    public async IAsyncEnumerable<string> StreamAsync(
        LorePrompt prompt, string model, [EnumeratorCancellation] CancellationToken ct = default)
    {
        // System + gated context go into a temp file (avoids arg-length/escaping
        // issues); the short question is the -p argument.
        var sysFile = Path.Combine(Path.GetTempPath(), $"poe-lore-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(sysFile, prompt.System + "\n\n" + prompt.Context, ct)
            .ConfigureAwait(false);

        // Neutral working dir so the CLI doesn't pull in this repo's CLAUDE.md / skills.
        var workDir = Path.GetTempPath();

        var psi = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workDir,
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
        psi.ArgumentList.Add("--system-prompt-file");
        psi.ArgumentList.Add(sysFile);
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

            // Se o consumidor abandonar o stream sem cancelar ct (socket caiu), o iterador é disposto
            // e cai no finally abaixo — que mata o processo. Dispose sozinho não encerra o `claude`.
            try
            {
            process.StandardInput.Close();

            var stderr = new StringBuilder();
            var stderrTask = DrainStderrAsync(process, stderr, ct);

            var sawPartial = false;
            string? errorMsg = null;

            // Timeout de INATIVIDADE: tolera um run longo e ativo, mas mata se o CLI travar sem saída.
            const int idleSeconds = 180;
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);

            while (true)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(idleSeconds));
                string? line;
                try
                {
                    line = await process.StandardOutput.ReadLineAsync(idle.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new LlmException($"a resposta travou (sem saída por {idleSeconds}s) — tente de novo.");
                }
                catch (OperationCanceledException) { throw; } // shutdown / cancelamento real
                if (line is null) break;
                if (line.Length == 0) continue;

                var parsed = StreamJson.Parse(line);
                if (parsed.IsError) errorMsg ??= parsed.Error;
                if (parsed.HasUsage) usage?.Record("lore", parsed.InputTokens, parsed.OutputTokens, parsed.CacheCreation, parsed.CacheRead, parsed.CostUsd);
                if (parsed.Texts.Count == 0) continue;

                if (parsed.Source == TextSource.Delta)
                {
                    sawPartial = true;
                    foreach (var t in parsed.Texts) yield return t;
                }
                else if (parsed.Source == TextSource.Assistant && !sawPartial)
                {
                    // Fallback when partial messages aren't emitted: the whole message.
                    foreach (var t in parsed.Texts) yield return t;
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
