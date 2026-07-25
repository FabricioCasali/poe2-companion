namespace PoeCompanion.Service.Logging;

/// <summary>
/// Frases do Client.txt que dependem do IDIOMA DO JOGO (não do idioma do sistema). O parser combina
/// as frases do idioma ativo COM as do inglês — várias linhas do engine saem em EN em qualquer
/// cliente, então o inglês é sempre um fallback seguro.
///
/// ┌──────────────────────────────────────────────────────────────────────────────┐
/// │ COMO ADICIONAR O SEU IDIOMA (leva 2 minutos)                                   │
/// ├──────────────────────────────────────────────────────────────────────────────┤
/// │ 1. Jogue com o cliente no idioma alvo e abra o Client.txt                      │
/// │    (…/Path of Exile 2/logs/Client.txt).                                        │
/// │ 2. Ache estas 3 linhas e copie SÓ o trecho fixo (sem o nome do personagem):    │
/// │    • Level up:  ": Nome (Classe) ⟨AQUI⟩ 42"      → EN: "is now level"          │
/// │    • Morte:     ": Nome ⟨AQUI⟩."                 → EN: "has been slain"         │
/// │    • Sussurro:  "@⟨DE⟩ Nome: …"  e  "@⟨PARA⟩ …"  → EN: "From" / "To"            │
/// │ 3. Copie o molde de <see cref="Portuguese"/> abaixo, troque o código BCP-47    │
/// │    e as frases, e some a entrada em <see cref="All"/>.                          │
/// │                                                                                │
/// │ Obs.: as frases são REGEX. Acento pode ir direto ("nível") ou como classe      │
/// │ ("n[íi]vel"). Se a frase tiver ponto/parênteses literais, escape com "\".      │
/// └──────────────────────────────────────────────────────────────────────────────┘
/// </summary>
public sealed record LogLocale(
    string Code,
    string[] LevelUpVerbs,   // entre "(Classe) " e o número.  ex EN: "is now level"
    string[] DeathVerbs,     // entre o nome e o ".".          ex EN: "has been slain"
    string[] WhisperFrom,    // sussurro RECEBIDO.             ex EN: "From"
    string[] WhisperTo)      // sussurro ENVIADO.              ex EN: "To"
{
    public static readonly LogLocale English = new(
        Code: "en",
        LevelUpVerbs: ["is now level"],
        DeathVerbs: ["has been slain"],
        WhisperFrom: ["From"],
        WhisperTo: ["To"]);

    public static readonly LogLocale Portuguese = new(
        Code: "pt-BR",
        LevelUpVerbs: ["chegou ao n[íi]vel"],
        DeathVerbs: ["morreu"],
        WhisperFrom: ["De"],
        WhisperTo: ["Para"]);

    // ===== Registre novos idiomas aqui (copie o molde de Portuguese e verifique no Client.txt real) =====
    // public static readonly LogLocale Spanish = new("es", ["sube al nivel"], ["ha muerto"], ["De"], ["Para"]);
    // public static readonly LogLocale French  = new("fr", ["est maintenant niveau"], ["est mort"], ["De"], ["À"]);

    /// <summary>Todos os idiomas suportados. Some aqui a entrada que você criou acima.</summary>
    public static readonly IReadOnlyList<LogLocale> All = [English, Portuguese];

    /// <summary>
    /// Idioma pedido (casa por código exato OU por prefixo BCP-47, ex "pt" → pt-BR), ou inglês se
    /// desconhecido. Vazio → pt-BR (default histórico do projeto; o EN entra sempre como fallback).
    /// </summary>
    public static LogLocale Resolve(string? gameLanguage)
    {
        if (string.IsNullOrWhiteSpace(gameLanguage)) return Portuguese;
        var lang = gameLanguage.Trim();
        return All.FirstOrDefault(l =>
                   lang.Equals(l.Code, StringComparison.OrdinalIgnoreCase) ||
                   lang.StartsWith(l.Code.Split('-')[0], StringComparison.OrdinalIgnoreCase))
               ?? English;
    }
}
