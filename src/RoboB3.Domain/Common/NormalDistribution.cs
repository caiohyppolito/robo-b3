namespace RoboB3.Domain.Common;

/// <summary>
/// Distribuição normal padrão. Existe porque o .NET não traz nem a acumulada nem a inversa, e as duas
/// são necessárias para descontar seleção: a inversa dá o Sharpe que o acaso alcança no melhor de N
/// tentativas, e a acumulada transforma o resultado em probabilidade.
/// </summary>
public static class NormalDistribution
{
    /// <summary>Acumulada (Zelen e Severo, A&amp;S 26.2.17). Erro máximo 7,5e-8.</summary>
    public static double Cdf(double z)
    {
        if (double.IsNaN(z))
        {
            return double.NaN;
        }

        var sign = z < 0 ? -1d : 1d;
        var x = Math.Abs(z) / Math.Sqrt(2);

        // Aproximação de Abramowitz e Stegun para a função erro.
        const double A1 = 0.254829592;
        const double A2 = -0.284496736;
        const double A3 = 1.421413741;
        const double A4 = -1.453152027;
        const double A5 = 1.061405429;
        const double P = 0.3275911;

        var t = 1d / (1d + (P * x));
        var erf = 1d - (((((((((A5 * t) + A4) * t) + A3) * t) + A2) * t) + A1) * t * Math.Exp(-x * x));
        return 0.5 * (1d + (sign * erf));
    }

    /// <summary>
    /// Inversa da acumulada (algoritmo de Acklam). Erro relativo abaixo de 1,2e-9.
    /// Fora de (0,1) não existe quantil: devolve infinito no limite e NaN além dele.
    /// </summary>
    public static double InverseCdf(double probability)
    {
        if (double.IsNaN(probability) || probability < 0 || probability > 1)
        {
            return double.NaN;
        }

        if (probability == 0)
        {
            return double.NegativeInfinity;
        }

        if (probability == 1)
        {
            return double.PositiveInfinity;
        }

        double[] a = [-3.969683028665376e+01, 2.209460984245205e+02, -2.759285104469687e+02, 1.383577518672690e+02, -3.066479806614716e+01, 2.506628277459239e+00];
        double[] b = [-5.447609879822406e+01, 1.615858368580409e+02, -1.556989798598866e+02, 6.680131188771972e+01, -1.328068155288572e+01];
        double[] c = [-7.784894002430293e-03, -3.223964580411365e-01, -2.400758277161838e+00, -2.549732539343734e+00, 4.374664141464968e+00, 2.938163982698783e+00];
        double[] d = [7.784695709041462e-03, 3.224671290700398e-01, 2.445134137142996e+00, 3.754408661907416e+00];

        const double Low = 0.02425;
        const double High = 1 - Low;

        if (probability < Low)
        {
            var q = Math.Sqrt(-2 * Math.Log(probability));
            return ((((((((((c[0] * q) + c[1]) * q) + c[2]) * q) + c[3]) * q) + c[4]) * q) + c[5])
                / (((((((((d[0] * q) + d[1]) * q) + d[2]) * q) + d[3]) * q) + 1));
        }

        if (probability > High)
        {
            var q = Math.Sqrt(-2 * Math.Log(1 - probability));
            return -((((((((((c[0] * q) + c[1]) * q) + c[2]) * q) + c[3]) * q) + c[4]) * q) + c[5])
                / (((((((((d[0] * q) + d[1]) * q) + d[2]) * q) + d[3]) * q) + 1));
        }

        var p = probability - 0.5;
        var r = p * p;
        return ((((((((((a[0] * r) + a[1]) * r) + a[2]) * r) + a[3]) * r) + a[4]) * r) + a[5]) * p
            / ((((((((((b[0] * r) + b[1]) * r) + b[2]) * r) + b[3]) * r) + b[4]) * r) + 1);
    }
}
