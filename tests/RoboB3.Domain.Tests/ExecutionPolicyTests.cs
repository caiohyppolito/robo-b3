using RoboB3.Domain.Common;
using RoboB3.Domain.Execution;

namespace RoboB3.Domain.Tests;

public class ExecutionPolicyTests
{
    private static ModeChangeContext Ready(bool? isDemo = true, string? confirmation = null) =>
        new(RobotHalted: true, OpenPositionsInCurrentMode: 0, AllowMt5: true, AllowRealAccount: true, FeedConnected: true, isDemo, confirmation);

    [Fact]
    public void Demo_com_todas_as_travas_liberadas_e_permitido()
    {
        ExecutionPolicy.EnsureCanChange(ExecutionMode.Paper, ExecutionMode.Mt5Demo, Ready());
    }

    [Theory]
    [InlineData(false, 0, true, true, true, "Trave o robô")]
    [InlineData(true, 2, true, true, true, "Encerre as 2 posições")]
    [InlineData(true, 0, false, true, true, "Execution:AllowMt5")]
    [InlineData(true, 0, true, false, true, "não está conectado")]
    [InlineData(true, 0, true, true, false, "conta logada no MT5 é real")]
    public void Cada_trava_impede_ir_para_demo(bool halted, int positions, bool allowMt5, bool connected, bool isDemo, string expected)
    {
        var context = new ModeChangeContext(halted, positions, allowMt5, true, connected, isDemo, null);

        var ex = Assert.Throws<DomainException>(() => ExecutionPolicy.EnsureCanChange(ExecutionMode.Paper, ExecutionMode.Mt5Demo, context));

        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Conta_real_exige_configuracao_conta_real_e_confirmacao_digitada()
    {
        Assert.Throws<DomainException>(() => ExecutionPolicy.EnsureCanChange(ExecutionMode.Paper, ExecutionMode.Mt5Real, Ready(isDemo: true, ExecutionPolicy.RealAccountConfirmation)));
        Assert.Throws<DomainException>(() => ExecutionPolicy.EnsureCanChange(ExecutionMode.Paper, ExecutionMode.Mt5Real, Ready(isDemo: false, "operar conta real")));
        Assert.Throws<DomainException>(() => ExecutionPolicy.EnsureCanChange(ExecutionMode.Paper, ExecutionMode.Mt5Real,
            Ready(isDemo: false, ExecutionPolicy.RealAccountConfirmation) with { AllowRealAccount = false }));

        ExecutionPolicy.EnsureCanChange(ExecutionMode.Paper, ExecutionMode.Mt5Real, Ready(isDemo: false, ExecutionPolicy.RealAccountConfirmation));
    }

    [Fact]
    public void Voltar_ao_simulado_so_exige_robo_travado_e_sem_posicoes()
    {
        var context = new ModeChangeContext(true, 0, AllowMt5: false, AllowRealAccount: false, FeedConnected: false, null, null);

        ExecutionPolicy.EnsureCanChange(ExecutionMode.Mt5Real, ExecutionMode.Paper, context);
        Assert.Throws<DomainException>(() => ExecutionPolicy.EnsureCanChange(ExecutionMode.Paper, ExecutionMode.Paper, context));
    }

    [Theory]
    [InlineData(ExecutionMode.Paper, false, null, false)]
    [InlineData(ExecutionMode.Mt5Demo, true, true, false)]
    [InlineData(ExecutionMode.Mt5Demo, true, false, true)]
    [InlineData(ExecutionMode.Mt5Real, true, true, true)]
    [InlineData(ExecutionMode.Mt5Real, false, false, true)]
    public void Detecta_conta_diferente_do_modo(ExecutionMode mode, bool connected, bool? isDemo, bool mismatch)
    {
        Assert.Equal(mismatch, ExecutionPolicy.FindAccountMismatch(mode, connected, isDemo) is not null);
    }

    [Theory]
    // Conta esperada igual à logada: segue.
    [InlineData(1_000_000_001L, 1_000_000_001L, false)]
    // Outra conta, também demo: é o caso de 15/11/2026, e tem de travar.
    [InlineData(1_000_000_001L, 2_000_000_002L, true)]
    // Sem conta esperada, a conferência não existe.
    [InlineData(null, 2_000_000_002L, false)]
    // Esperar uma conta e não saber qual está logada não é "tudo certo".
    [InlineData(1_000_000_001L, null, true)]
    public void Detecta_conta_diferente_da_esperada(long? expected, long? logged, bool mismatch)
    {
        var reason = ExecutionPolicy.FindAccountMismatch(
            ExecutionMode.Mt5Demo, feedConnected: true, accountIsDemo: true, logged, expected);

        Assert.Equal(mismatch, reason is not null);
    }

    [Fact]
    public void O_motivo_da_conta_divergente_diz_as_duas_contas()
    {
        // A mensagem é o que aparece no painel e no registro: sem os dois números, quem investiga depois
        // do pregão não sabe o que estava logado nem o que era esperado.
        var reason = ExecutionPolicy.FindAccountMismatch(
            ExecutionMode.Mt5Demo, feedConnected: true, accountIsDemo: true, 2_000_000_002L, 1_000_000_001L);

        Assert.NotNull(reason);
        Assert.Contains("1000000001", reason, StringComparison.Ordinal);
        Assert.Contains("2000000002", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Simulado_nao_confere_conta_nenhuma()
    {
        // No simulado não há corretora: exigir conta certa travaria o robô por nada.
        Assert.Null(ExecutionPolicy.FindAccountMismatch(
            ExecutionMode.Paper, feedConnected: false, accountIsDemo: null, null, 1_000_000_001L));
    }
}
