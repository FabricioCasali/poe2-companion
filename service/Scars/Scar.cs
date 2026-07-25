namespace PoeCompanion.Service.Scars;

/// <summary>
/// Uma cicatriz permanente do personagem — uma memória forjada pela morte que passa a colorir a
/// voz do Lore e a enviesar o coach do Assist. Não muda o jogo; muda como o Companion fala sobre
/// a sua jornada. Persistida por personagem (nunca desbota — decisão de design).
/// </summary>
/// <param name="Id">Slug do catálogo: <c>first-blood</c> | <c>nemesis</c> | <c>cursed-ground</c> | <c>spiral</c>.</param>
/// <param name="Cause">O algoz: nome do chefe (nemesis), rótulo da área (cursed-ground) ou "" (marcos).</param>
/// <param name="CauseKey">Chave de deduplicação estável (nome do chefe / código da área). Vazio p/ marcos únicos.</param>
/// <param name="BornAt">Rótulo de fronteira do momento em que nasceu (ex.: "Ato 1 Normal (área nível 6)").</param>
/// <param name="Ts">Quando se formou.</param>
/// <param name="Avenged">Só nemesis: o algoz tombou depois — a cicatriz virou aço (arco de redenção).</param>
public sealed record Scar(
    string Id, string Cause, string CauseKey, string BornAt, DateTime Ts, bool Avenged = false)
{
    /// <summary>Título de exibição (Agora/UI), já resolvido com o algoz.</summary>
    public string Title => Id switch
    {
        "first-blood" => "Primeiro Sangue",
        "nemesis" => Avenged ? $"Vingança Consumada: {Cause}" : $"Nêmese: {Cause}",
        "cursed-ground" => $"Solo Amaldiçoado: {Cause}",
        "spiral" => "Espiral",
        _ => Id,
    };
}

/// <summary>Contexto de uma morte, montado no instante em que o log a registra (o log só diz "X morreu",
/// então o algoz é inferido por proximidade: o último chefe cuja fala foi capturada perto da morte).</summary>
public sealed record DeathContext(
    string Character, string BornAt, string? AreaCode, string AreaLabel, string? NearbyBoss, DateTime Ts);

/// <summary>
/// Catálogo curado: os limiares que forjam cada cicatriz e os textos (voz do Lore + viés do Assist).
/// Nós escrevemos a voz — previsível e com tom — em vez de deixar o LLM inventar o traço na hora.
/// </summary>
public static class ScarCatalog
{
    public const int NemesisAt = 3;     // mortes ao mesmo chefe até virar nêmese
    public const int CursedAt = 3;      // mortes na mesma área até o solo virar maldito
    public const int SpiralCount = 4;   // mortes numa janela curta = death-spiral
    public const int SpiralWindowMinutes = 6;

    /// <summary>Linha de voz p/ o Lore — uma diretriz de COMO colorir, não um assunto a puxar.</summary>
    public static string LoreLine(Scar s) => s.Id switch
    {
        "first-blood" =>
            $"O herói provou a morte pela primeira vez em {s.BornAt}. Não é mais invulnerável — " +
            "deixe essa primeira queda ecoar de leve na voz, sem dramatizar.",
        "nemesis" when s.Avenged =>
            $"{s.Cause}, que outrora ceifou o herói vezes seguidas, tombou. O medo virou aço: ao " +
            $"tocar em {s.Cause}, a voz é de quem venceu o próprio algoz — endurecida, não assombrada.",
        "nemesis" =>
            $"{s.Cause} já matou o herói o bastante para virar um fantasma pessoal. Quando o assunto " +
            $"tangenciar {s.Cause}, deixe transparecer a tensão e o rancor — sempre dentro da fronteira.",
        "cursed-ground" =>
            $"{s.Cause} tomou o herói mais de uma vez; o lugar carrega peso. Ao mencioná-lo, deixe a " +
            "hesitação aparecer, como quem volta a um lugar onde já sangrou.",
        "spiral" =>
            "Houve um momento em que as mortes vieram em cascata e o herói despencou. Essa fragilidade " +
            "ficou como cicatriz — sob pressão, a voz do medo é real, ainda que ele siga em frente.",
        _ => "",
    };

    /// <summary>
    /// Fala LIMPA pro jogador (card da cicatriz na UI) — sem diretriz de narração, ao contrário do
    /// <see cref="LoreLine"/> (que é instrução p/ a voz). Vazia → o front cai no chip simples.
    /// </summary>
    public static string CardLine(Scar s) => s.Id switch
    {
        "first-blood" =>
            $"A primeira vez que a morte te alcançou, em {s.BornAt}. A ilusão de ser intocável ficou para trás.",
        "nemesis" when s.Avenged =>
            $"{s.Cause} te ceifou vezes seguidas — até o dia em que tombou. O medo virou aço.",
        "nemesis" =>
            $"{s.Cause} já te matou o bastante para virar um fantasma pessoal. A conta ainda não foi saldada.",
        "cursed-ground" =>
            $"{s.Cause} tomou você mais de uma vez. O chão ali carrega o peso do que sangrou.",
        "spiral" =>
            "Houve um momento em que as mortes vieram em cascata e você despencou. A cicatriz dessa queda ficou.",
        _ => "",
    };

    /// <summary>Linha de viés p/ o Assist (coaching). Vazia quando a cicatriz é só marco emocional.</summary>
    public static string? AssistLine(Scar s) => s.Id switch
    {
        "nemesis" when !s.Avenged =>
            $"O jogador morre repetidamente para {s.Cause}. Priorize a mitigação do tipo de dano desse " +
            "encontro e a recuperação/sustain; aponte onde a build cede contra picos de dano de chefe.",
        "cursed-ground" =>
            $"Mortes concentradas em {s.Cause}. Avalie se o gargalo é densidade/tipo de inimigo daquela " +
            "área e sugira defesa ou ritmo (kite/pull) adequados àquele contexto.",
        "spiral" =>
            "Histórico de death-spiral (várias mortes em sequência curta). Cheque os buffers de " +
            "sobrevivência (vida/ES efetivos, recuperação instantânea, um 'botão de pânico' defensivo) " +
            "e recomende margem de segurança maior.",
        _ => null, // first-blood e nemesis vingada não enviesam a análise técnica
    };
}
