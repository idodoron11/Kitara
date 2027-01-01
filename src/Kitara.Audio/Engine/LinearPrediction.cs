namespace Kitara.Audio;

/// <summary>Goes on with a sound where its samples end: Burg's method finds how each sample follows from those before it.</summary>
internal static class LinearPrediction
{
    /// <summary>Samples that each one is predicted from: enough for a chord, and quick to find.</summary>
    private const int Order = 32;

    /// <summary>Fills <paramref name="future"/> with what <paramref name="past"/> would go on with. What it makes never grows without end.</summary>
    public static void Extend(ReadOnlySpan<double> past, Span<double> future)
    {
        var coefficients = Fit(past, Math.Min(Order, past.Length / 3));
        var known = new double[past.Length + future.Length];
        past.CopyTo(known);
        for (var i = past.Length; i < known.Length; i++)
        {
            for (var k = 0; k < coefficients.Length; k++) known[i] += coefficients[k] * known[i - 1 - k];
        }

        known.AsSpan(past.Length).CopyTo(future);
    }

    /// <summary>The weights of the samples before, nearest first, that predict <paramref name="samples"/> best in both directions.</summary>
    private static double[] Fit(ReadOnlySpan<double> samples, int order)
    {
        double[] forward = [.. samples], backward = [.. samples];
        var weights = new double[order];
        var previous = new double[order];
        for (var m = 0; m < order; m++)
        {
            double product = 0, power = 0;
            for (var i = m + 1; i < samples.Length; i++)
            {
                product += forward[i] * backward[i - 1];
                power += (forward[i] * forward[i]) + (backward[i - 1] * backward[i - 1]);
            }

            if (power <= 1e-20) break; // silence, or predicted already
            var reflection = 2 * product / power;
            weights.AsSpan(0, m).CopyTo(previous);
            for (var k = 0; k < m; k++) weights[k] = previous[k] - (reflection * previous[m - 1 - k]);
            weights[m] = reflection;
            for (var i = samples.Length - 1; i > m; i--)
            {
                (forward[i], backward[i]) = (forward[i] - (reflection * backward[i - 1]), backward[i - 1] - (reflection * forward[i]));
            }
        }

        return weights;
    }
}
