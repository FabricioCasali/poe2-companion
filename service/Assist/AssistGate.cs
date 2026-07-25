using System.Text;
using PoeCompanion.Service.Gems;

namespace PoeCompanion.Service.Assist;

/// <summary>
/// Builds the coaching prompt: picks the build source (pasted code vs. live character),
/// hands the model the detected character + current progress, and lets the pob_mcp tools
/// supply the numbers. The LLM does the analysis; this class only frames it.
///
/// Parallels <see cref="Lore.LoreGate"/> in shape (default system prompt, overridable from
/// prompts/assist-system.txt) but has its own vocabulary. Stateless — the character and
/// build come in per request.
/// </summary>
public sealed class AssistGate
{
    private const string DefaultSystem =
        "Você é um coach de build de Path of Exile 2. Use o MCP `path-of-building-2` para " +
        "carregar a build (import_build com o código, ou import_character com o nome) e " +
        "analisá-la (calc_stats, get_defenses, optimize_supports, optimize_runes) antes de " +
        "opinar. Responda em português, conciso e priorizado, citando os números que " +
        "sustentam cada sugestão. Não invente dados.";

    private readonly string _system;
    private readonly string _idCatalog;

    public AssistGate(string? systemPromptOverride = null, GemCatalog? catalog = null)
    {
        _system = string.IsNullOrWhiteSpace(systemPromptOverride) ? DefaultSystem : systemPromptOverride;
        _idCatalog = catalog is null ? "" : BuildIdCatalog(catalog);
    }

    /// <summary>
    /// Lista compacta id→nome de TODAS as gemas do jogo, injetada no contexto para o modelo
    /// referenciar entidades só por id válido (tokens <c>{{id}}</c> / from / to / ref do contrato de
    /// blocos). Os ids são os mesmos slugs do <see cref="GemCatalog.Slug"/> usados no front.
    /// </summary>
    private static string BuildIdCatalog(GemCatalog catalog)
    {
        var skills = catalog.Gems.Where(g => g.Kind != "support")
            .Select(g => $"{GemCatalog.Slug(g.Name)}={g.Name}");
        var supports = catalog.Gems.Where(g => g.Kind == "support")
            .Select(g => $"{GemCatalog.Slug(g.Name)}={g.Name}");
        var sb = new StringBuilder();
        sb.Append("CATÁLOGO DE IDS VÁLIDOS — ao usar os tokens de entidade do contrato de blocos ");
        sb.Append("({{id}}, ou os campos from/to/ref), use SOMENTE um id desta lista. NUNCA invente um id: ");
        sb.Append("se a gema não estiver aqui, escreva em texto puro (sem {{}}).\n");
        sb.Append("SKILLS: ").Append(string.Join(" · ", skills)).Append('\n');
        sb.Append("SUPORTES: ").Append(string.Join(" · ", supports));
        return sb.ToString();
    }

    /// <summary>
    /// Frame a coaching request. <paramref name="buildCode"/> (a share code or pobb.in link)
    /// wins when present; otherwise the model imports the live character named
    /// <paramref name="charName"/>.
    /// </summary>
    public AssistPrompt BuildPrompt(
        string? charName, string? charClass, string? buildCode, string question, string location,
        string? scarBias = null, string? passiveSummary = null)
    {
        var sb = new StringBuilder();
        string label;

        if (!string.IsNullOrWhiteSpace(buildCode))
        {
            sb.Append("FONTE DA BUILD: código/link colado pelo jogador — importe com import_build:\n");
            sb.Append(buildCode.Trim());
            label = "código colado";
        }
        else if (!string.IsNullOrWhiteSpace(charName))
        {
            var cls = string.IsNullOrWhiteSpace(charClass) ? "" : $" (classe {charClass})";
            sb.Append($"FONTE DA BUILD: personagem ao vivo '{charName}'{cls} — importe com ");
            sb.Append($"import_character('{charName}').");
            label = charName;
        }
        else
        {
            sb.Append("FONTE DA BUILD: não detectada no log. Chame list_characters() e use o ");
            sb.Append("personagem mais recente/relevante, ou peça ao jogador para escolher.");
            label = "personagem";
        }

        sb.Append("\nLOCALIZAÇÃO ATUAL DO JOGADOR: ").Append(location).Append('.');

        // Viés das cicatrizes: onde o jogador comprovadamente apanha (padrões de morte).
        if (!string.IsNullOrWhiteSpace(scarBias))
            sb.Append('\n').Append(scarBias);

        // Árvore de talentos atual (pedras-chave + notáveis) — fundamenta conselhos sobre passivas.
        if (!string.IsNullOrWhiteSpace(passiveSummary))
            sb.Append('\n').Append(passiveSummary);

        // Catálogo de ids válidos p/ os tokens de entidade do contrato de blocos (só em run fresco).
        if (_idCatalog.Length > 0)
            sb.Append("\n\n").Append(_idCatalog);

        return new AssistPrompt(_system, sb.ToString(), question, label);
    }
}
