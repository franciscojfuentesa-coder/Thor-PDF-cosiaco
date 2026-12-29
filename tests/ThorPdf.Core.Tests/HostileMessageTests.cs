using System.Reflection;
using ThorPdf.Core.Ipc;
using Xunit;

namespace ThorPdf.Core.Tests;

/// <summary>
/// Mensajes dañados al azar para todos los lectores del protocolo: o se entienden o se rechazan con ProtocolException. Cualquier otra excepción cierra el motor o la ventana.
/// THOR_CAMPANA=segundos lo alarga; con la misma THOR_SEMILLA salen los mismos mensajes.
/// </summary>
public class HostileMessageTests
{
    [Fact]
    public void AnyMessage_IsUnderstoodOrRejected()
    {
        var decoders = typeof(MessageCodec).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name.StartsWith("Decode", StringComparison.Ordinal) && !m.IsGenericMethod && m.GetParameters() is [{ ParameterType: var first }, ..] && first == typeof(byte[])).ToArray();
        Assert.True(decoders.Length > 60, $"Solo se encontraron {decoders.Length} lectores.");
        int seed = int.TryParse(Environment.GetEnvironmentVariable("THOR_SEMILLA"), out int s) ? s : 20261229;
        double seconds = double.TryParse(Environment.GetEnvironmentVariable("THOR_CAMPANA"), out double c) ? c : 0;
        var random = new Random(seed);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var good = new List<byte[]>[decoders.Length]; // lo que se entendió sirve de base para lo siguiente
        for (int i = 0; i < good.Length; i++) good[i] = [];

        long tried = 0;
        for (int round = 0; round < 400 || clock.Elapsed.TotalSeconds < seconds; round++)
        {
            for (int d = 0; d < decoders.Length; d++)
            {
                byte[] message = Make(random, good[d]);
                var arguments = decoders[d].GetParameters().Skip(1).Select(p => Argument(p, random)).Prepend(message).ToArray();
                tried++;
                try
                {
                    decoders[d].Invoke(null, arguments);
                    if (good[d].Count < 200) good[d].Add(message);
                    else good[d][random.Next(200)] = message;
                }
                catch (TargetInvocationException e) when (e.InnerException is ProtocolException) { }
                catch (TargetInvocationException e)
                {
                    found.TryAdd($"{decoders[d].Name}: {e.InnerException!.GetType().Name}", $"{Convert.ToHexString(message.AsSpan(0, Math.Min(60, message.Length)))} {e.InnerException.StackTrace?.Split('\n')[0].Trim()}");
                }
            }
        }
        Assert.True(found.Count == 0, $"{tried} mensajes, semilla {seed}:\n{string.Join('\n', found.Select(f => $"{f.Key} · {f.Value}"))}");
    }

    private static object? Argument(ParameterInfo p, Random random) =>
        p.ParameterType == typeof(int) ? random.Next(1, 5000) :
        p.ParameterType == typeof(bool) ? random.Next(2) == 0 :
        p.ParameterType == typeof(RenderPageRequest) ? new RenderPageRequest(0, random.Next(1, 5), random.Next(1, 5), random.Next(4)) :
        p.HasDefaultValue ? p.DefaultValue :
        p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : throw new NotSupportedException($"{p.Member.Name} pide {p.ParameterType}: agréguelo aquí.");

    private static byte[] Make(Random random, List<byte[]> good)
    {
        byte[] m;
        if (good.Count > 0 && random.Next(4) != 0)
        {
            m = [.. good[random.Next(good.Count)]];
            if (random.Next(3) == 0) Array.Resize(ref m, Math.Max(0, m.Length + random.Next(-8, 24)));
        }
        else
        {
            // Los números de un mensaje son casi siempre pequeños: con bytes al azar no se pasaría del primer campo.
            m = new byte[random.Next(0, random.Next(4) == 0 ? 600 : 80)];
            for (int i = 0; i < m.Length; i += 4) if (random.Next(3) != 0) m[i] = (byte)random.Next(0, random.Next(3) == 0 ? 256 : 4);
        }
        for (int n = random.Next(4); n > 0 && m.Length > 0; n--)
        {
            int at = random.Next(m.Length);
            ReadOnlySpan<int> odd = [0, 1, -1, int.MaxValue, int.MinValue, 0x7FC00000, 0x7F800000, 65536, 0x3F800000];
            if (random.Next(2) == 0) m[at] = (byte)random.Next(256);
            else BitConverter.GetBytes(odd[random.Next(odd.Length)]).AsSpan(0, Math.Min(4, m.Length - at)).CopyTo(m.AsSpan(at));
        }
        return m;
    }
}
