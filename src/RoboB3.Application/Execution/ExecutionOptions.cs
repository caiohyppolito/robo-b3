namespace RoboB3.Application.Execution;

/// <summary>
/// Travas de configuração para enviar ordens (seção "Execution"). Ambas nascem desligadas.
/// </summary>
public sealed class ExecutionOptions
{
    public const string SectionName = "Execution";

    /// <summary>Permite os modos que enviam ordens ao MetaTrader 5.</summary>
    public bool AllowMt5 { get; set; }

    /// <summary>Permite operar a conta real (além de AllowMt5).</summary>
    public bool AllowRealAccount { get; set; }

    /// <summary>
    /// Número da conta que o robô espera encontrar logada no MetaTrader 5. Nulo desliga a conferência.
    ///
    /// <para>Existe por causa de 15/11/2026: o terminal estava logado em uma conta em USD, sem nenhum
    /// símbolo da B3, e o robô pedia WIN e WDO levando 404 a cada ciclo — sem travar, sem auditar, só
    /// repetindo a mensagem. Em um teste de 30 pregões isso passaria por "rodando" durante 30 dias.</para>
    ///
    /// <para>Conferir o tipo da conta (demo ou real) não bastava: as duas eram demo. O que divergia era
    /// <b>qual</b> conta.</para>
    /// </summary>
    public long? ExpectedLogin { get; set; }
}
