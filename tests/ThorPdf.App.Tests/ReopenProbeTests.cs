using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using ThorPdf.App.ViewModels;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>Diagnóstico temporal: cuánto tarda volver a abrir, y en qué, con el equipo libre y con otros programas ocupándolo.</summary>
[Collection("Preferencias")]
public sealed class ReopenProbeTests : ConversionWindow
{
    [Fact]
    public void Reopening_HowLong()
    {
        var told = new List<string> { $"{Environment.ProcessorCount} procesadores, {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 20} MB" };
        string path = Path.Combine(_dir, "Ficticio.pdf");
        File.WriteAllBytes(path, UndoSequenceTests.Page(20_000));
        foreach (var (name, burners, write) in new[] { ("libre", 0, false), ("procesador lleno", Environment.ProcessorCount * 2, false), ("disco ocupado", 1, true), ("todo", Environment.ProcessorCount * 2, true) })
        {
            using var stop = new CancellationTokenSource();
            var load = Enumerable.Range(0, burners).Select(_ => new Thread(() => { double x = 1; while (!stop.IsCancellationRequested) x = Math.Sqrt(x + 1); }) { IsBackground = true }).ToList();
            if (write)
            {
                load.Add(new Thread(() =>
                {
                    string big = Path.Combine(_dir, "relleno.bin");
                    byte[] block = new byte[16 << 20];
                    new Random(1).NextBytes(block);
                    while (!stop.IsCancellationRequested)
                    {
                        using (var file = new FileStream(big, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.None)) for (int i = 0; i < 60 && !stop.IsCancellationRequested; i++) file.Write(block);
                    }
                    File.Delete(big);
                }) { IsBackground = true });
            }
            load.ForEach(t => t.Start());
            var times = new List<(long Total, string Detail)>();
            WpfThread.Run(() =>
            {
                var w = new MainWindow { AskBeforeExit = _ => MessageBoxResult.Yes, WindowState = WindowState.Maximized };
                var open = (ObservableCollection<DocumentViewModel>)typeof(MainWindow).GetField("_documents", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;
                w.Show();
                var all = Stopwatch.StartNew();
                for (int i = 0; i < 40 && all.Elapsed < TimeSpan.FromSeconds(50); i++)
                {
                    var clock = Stopwatch.StartNew();
                    WpfThread.Wait(w.OpenFileAsync(path), 60);
                    var doc = open[0];
                    times.Add((clock.ElapsedMilliseconds, $"{doc.OpenDetail} {doc.EngineReply} {doc.Error}"));
                    if (i % 2 == 0) WpfThread.Pump();
                    WpfThread.Wait(doc.DisposeAsync().AsTask(), 60);
                    open.Remove(doc);
                }
                w.Close();
            }, minutes: 4);
            stop.Cancel();
            load.ForEach(t => t.Join());
            var sorted = times.OrderBy(t => t.Total).ToList();
            told.Add($"{name}: {sorted.Count} veces, mediana {sorted[sorted.Count / 2].Total} ms, peor {sorted[^1].Total} ms {sorted[^1].Detail}, segunda {sorted[^2].Total} ms {sorted[^2].Detail}");
        }
        Assert.Fail(string.Join("\n", told));
    }
}
