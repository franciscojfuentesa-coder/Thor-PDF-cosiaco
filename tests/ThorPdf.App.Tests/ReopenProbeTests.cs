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
        int cores = Environment.ProcessorCount;
        var told = new List<string> { $"MEDIDA {cores} procesadores, {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 20} MB" };
        string path = Path.Combine(_dir, "Ficticio.pdf");
        File.WriteAllBytes(path, UndoSequenceTests.Page(20_000));
        foreach (var (name, burners, priority) in new[]
        {
            ("libre, mínima", 0, ThreadPriority.Lowest), ("lleno x1, mínima", cores, ThreadPriority.Lowest), ("lleno x1, normal", cores, ThreadPriority.Normal),
            ("lleno x2, mínima", 2 * cores, ThreadPriority.Lowest), ("lleno x2, normal", 2 * cores, ThreadPriority.Normal),
        })
        {
            RenderCache.PackedPage.PackPriority = priority;
            // En otros programas, como en la vida real.
            var load = Enumerable.Range(0, burners).Select(_ => Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"while($true){}\"") { CreateNoWindow = true, UseShellExecute = false })!).ToList();
            var times = new List<(long Done, string Detail)>();
            try
            {
                Thread.Sleep(burners > 0 ? 4000 : 0);
                WpfThread.Run(() =>
                {
                    var w = new MainWindow { AskBeforeExit = _ => MessageBoxResult.Yes, WindowState = WindowState.Maximized };
                    var open = (ObservableCollection<DocumentViewModel>)typeof(MainWindow).GetField("_documents", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;
                    w.Show();
                    var all = Stopwatch.StartNew();
                    for (int i = 0; i < 30 && all.Elapsed < TimeSpan.FromSeconds(30); i++)
                    {
                        var clock = Stopwatch.StartNew();
                        var paused = GC.GetTotalPauseDuration();
                        int gcs = GC.CollectionCount(0);
                        long done = -1;
                        var task = w.OpenFileAsync(path);
                        _ = task.ContinueWith(_ => done = clock.ElapsedMilliseconds, TaskScheduler.Default);
                        WpfThread.Wait(task, 100);
                        long pumped = clock.ElapsedMilliseconds;
                        var doc = open[0];
                        var until = Stopwatch.StartNew();
                        while (doc.Pages[0].Image is null && until.Elapsed < TimeSpan.FromSeconds(20)) { System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); Thread.Sleep(5); }
                        long drawn = clock.ElapsedMilliseconds;
                        WpfThread.Wait(doc.DisposeAsync().AsTask(), 100);
                        open.Remove(doc);
                        times.Add((done, $"[abierto {done}, atendido {pumped}, dibujado {drawn}, cerrado {clock.ElapsedMilliseconds}; recolecciones {GC.CollectionCount(0) - gcs}, detenido {(GC.GetTotalPauseDuration() - paused).TotalMilliseconds:0} ms; motor {doc.EngineReply}; {doc.OpenDetail}{doc.Error}]"));
                    }
                    w.Close();
                }, minutes: 5);
            }
            catch (Exception ex) { told.Add($"MEDIDA {name}: {ex.Message.Split('\n')[0]}"); }
            finally
            {
                foreach (var p in load) { p.Kill(); p.Dispose(); }
            }
            var sorted = times.OrderBy(t => t.Done).ToList();
            if (sorted.Count > 0) told.Add($"MEDIDA {name}: {sorted.Count} veces; mediana {sorted[sorted.Count / 2].Detail}; peores {string.Join(" ", sorted.TakeLast(2).Select(s => s.Detail))}");
        }
        Assert.Fail(string.Join("\n", told));
    }
}
