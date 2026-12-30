using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using ThorPdf.App.Engine;
using ThorPdf.Core.Imaging;
using ThorPdf.Core.Ipc;

namespace ThorPdf.App.ViewModels;

/// <summary>
/// Caché única, para todas las pestañas, de páginas y miniaturas ya dibujadas que salieron de pantalla (para volver a
/// ellas al instante sin pedirlas al motor). Tiene un tope total que depende de la RAM del equipo y baja cuando
/// Windows avisa que queda poca memoria libre. Al pasarse del tope se descartan primero las de pestañas que no se
/// están mirando y, entre ellas, las usadas hace más tiempo. Lo que está en pantalla no está aquí: solo lo descartable.
/// Las páginas más recientes se guardan tal cual y las demás, comprimidas sin pérdida: así caben muchas más en la mitad de la memoria. Todo ocurre en el hilo de la ventana, menos
/// comprimir y descomprimir.
/// </summary>
internal static class RenderCache
{
    private sealed class Entry(object owner, bool isThumb, int page, double zoom, int rotation, BitmapSource image)
    {
        public object Owner => owner;
        public bool IsThumb => isThumb;
        public int Page => page;
        public double Zoom => zoom;
        public int Rotation => rotation;

        /// <summary>Null: solo queda comprimida.</summary>
        public BitmapSource? Image = image;
        public PackedPage? Packed;

        /// <summary>Se intentó comprimir y no se achica.</summary>
        public bool StaysAsIs;

        public long ImageBytes => Image is null ? 0 : (long)Image.PixelWidth * Image.PixelHeight * 4;
        public long Bytes => ImageBytes + (Packed?.Pixels.Bytes ?? 0);
    }

    /// <summary>Una página comprimida y con qué resolución se dibujó.</summary>
    internal sealed record PackedPage(PackedPixels Pixels, double DpiX, double DpiY)
    {
        /// <summary>Se comprime de a una: basta con uno. Con una página enorme crece, y entonces no se conserva.</summary>
        private static MemoryStream s_work = new();
        private const int MaxWork = 4 << 20;

        internal static ThreadPriority PackPriority = ThreadPriority.Lowest;
        internal static long PackMs, PackMax;

        /// <summary>La imagen, idéntica. Se puede llamar desde cualquier hilo.</summary>
        public BitmapSource Unpack()
        {
            byte[] pixels = PayloadPool.Rent(Pixels.PixelBytes);
            Pixels.Unpack(pixels);
            var image = BitmapFactory.Create(new PageBitmap(Pixels.Width, Pixels.Height, pixels), DpiX, DpiY);
            s_packed.AddOrUpdate(image, this);
            return image;
        }

        public static PackedPage? Of(BitmapSource image)
        {
            byte[] pixels = PayloadPool.Rent(checked(image.PixelWidth * image.PixelHeight * 4));
            try
            {
                image.CopyPixels(pixels, image.PixelWidth * 4, 0);
                // Con menos prioridad que dibujar y mover la página: solo usa el procesador que sobra. Nada más que esto, para no detener a nadie que espere.
                var thread = Thread.CurrentThread;
                var priority = thread.Priority;
                thread.Priority = PackPriority;
                PackedPixels? packed;
                try
                {
                    packed = PackedPixels.Pack(pixels, image.PixelWidth, image.PixelHeight, s_work);
                }
                finally
                {
                    thread.Priority = priority;
                }
                return packed is null ? null : new PackedPage(packed, image.DpiX, image.DpiY);
            }
            finally
            {
                PayloadPool.Return(pixels);
                if (s_work.Capacity > MaxWork) s_work = new MemoryStream();
            }
        }
    }

    /// <summary>La forma comprimida de una imagen que ya la tuvo: si vuelve a salir de pantalla no se comprime otra vez. Va con la imagen misma, así que nunca puede ser la de otra versión de la página.</summary>
    private static readonly ConditionalWeakTable<BitmapSource, PackedPage> s_packed = new();

    private static readonly LinkedList<Entry> s_entries = new(); // primero = usado más recientemente
    private static long s_pageBytes;
    private static long s_thumbBytes;

    /// <summary>Pestaña que se está mirando: sus imágenes son las últimas en descartarse.</summary>
    public static object? ActiveOwner { get; set; }

    /// <summary>Documentos a la vista en otras ventanas, como al comparar: también son los últimos en descartarse. El tope es el mismo para todos.</summary>
    private static readonly HashSet<object> s_beside = [];

    public static void ShowBeside(object owner) => s_beside.Add(owner);

    public static void HideBeside(object owner) => s_beside.Remove(owner);

    private static bool IsActive(object owner) => owner == ActiveOwner || s_beside.Contains(owner);

    public static long PageBytes => s_pageBytes;

    /// <summary>Páginas guardadas, y cuántas de ellas solo comprimidas.</summary>
    public static (int All, int Packed) PageCounts => (s_entries.Count(e => !e.IsThumb), s_entries.Count(e => !e.IsThumb && e.Image is null));

    /// <summary>Cambia cada vez que se olvida algo por <see cref="Invalidate"/>: lo que se estaba descomprimiendo puede ser de antes del cambio.</summary>
    public static int Changes { get; private set; }

    public static long ThumbBytes => s_thumbBytes;

    /// <summary>
    /// Tope para páginas: 1/160 de la RAM (entre 40 y 80 MB). Si la memoria del equipo está ocupada sobre el 80 %, la mitad; sobre el 90 %, lo mínimo.
    /// </summary>
    public static long PageBudget
    {
        get
        {
            long budget = Math.Clamp(TotalRam / 160, 40L << 20, 80L << 20);
            int load = MemoryLoadPercent();
            return load >= 90 ? 16L << 20 : load >= 80 ? budget / 2 : budget;
        }
    }

    /// <summary>Cuánto de ese tope pueden ocupar las páginas sin comprimir: las últimas que se vieron.</summary>
    public static long AsIsBudget => PageBudget * 2 / 5;

    /// <summary>RAM del equipo.</summary>
    public static long TotalRam => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    public static long ThumbBudget => MemoryLoadPercent() >= 90 ? 4L << 20 : 16L << 20;

    public static void Put(object owner, bool isThumb, int page, double zoom, int rotation, BitmapSource image)
    {
        for (var node = s_entries.First; node is not null;)
        {
            var next = node.Next;
            if (node.Value.Owner == owner && node.Value.IsThumb == isThumb && node.Value.Page == page) Drop(node);
            node = next;
        }
        var entry = new Entry(owner, isThumb, page, zoom, rotation, image);
        if (!isThumb && s_packed.TryGetValue(image, out var packed)) entry.Packed = packed;
        s_entries.AddFirst(entry);
        if (isThumb) s_thumbBytes += entry.Bytes; else s_pageBytes += entry.Bytes;
        if (!isThumb)
        {
            s_lastPut = Environment.TickCount64;
            if (NextToPack() is not null && !s_packing) _ = PackAsync();
        }
        Trim();
    }

    private static bool s_packing;

    /// <summary>Queda alguna página por comprimir.</summary>
    public static bool IsPacking => s_packing;

    /// <summary>Cuándo se guardó la última página: mientras se avanza, llegan una tras otra.</summary>
    private static long s_lastPut;

    /// <summary>Sin páginas nuevas durante este rato, quien lee se detuvo: es el momento de comprimir.</summary>
    private const int QuietMilliseconds = 200;

    /// <summary>
    /// Las páginas que ya no son de las últimas quedan solo comprimidas. Se comprimen de a una, en segundo plano, empezando por la más antigua, cuando se deja de avanzar; solo si el espacio
    /// está por acabarse no se espera, porque sin comprimir habría que descartarlas.
    /// </summary>
    private static async Task PackAsync()
    {
        s_packing = true;
        try
        {
            while (true)
            {
                while (Environment.TickCount64 - s_lastPut < QuietMilliseconds && s_pageBytes < PageBudget * 3 / 4) await Task.Delay(50);
                if (NextToPack() is not { Image: { } image } entry) return;
                PackedPage? packed = null;
                try
                {
                    packed = await Task.Run(() => PackedPage.Of(image));
                }
                catch (Exception ex) when (ex is OutOfMemoryException or COMException or InvalidOperationException)
                {
                    // Queda sin comprimir, dentro del mismo tope.
                }
                if (packed is null) entry.StaysAsIs = true;
                else
                {
                    s_packed.AddOrUpdate(image, packed); // por si mientras tanto volvió a la pantalla
                    if (s_entries.Contains(entry))
                    {
                        entry.Packed = packed;
                        s_pageBytes += packed.Pixels.Bytes;
                    }
                }
                NextToPack(); // la recién comprimida suelta su imagen
                Trim();
            }
        }
        finally
        {
            s_packing = false;
        }
    }

    /// <summary>Suelta las imágenes que ya tienen su forma comprimida y no son de las últimas. Devuelve la más antigua que falta por comprimir.</summary>
    private static Entry? NextToPack()
    {
        long asIs = 0, limit = AsIsBudget;
        Entry? next = null;
        for (var node = s_entries.First; node is not null; node = node.Next)
        {
            var e = node.Value;
            if (e.IsThumb || e.Image is null || (asIs += e.ImageBytes) <= limit) continue;
            if (e.Packed is not null) OnlyPacked(e);
            else if (!e.StaysAsIs) next = e;
        }
        return next;
    }

    private static void OnlyPacked(Entry e)
    {
        s_pageBytes -= e.ImageBytes;
        e.Image = null;
    }

    /// <summary>Saca de la caché la imagen de esa página si sigue sirviendo (mismo zoom y giro). Si solo queda comprimida, null: se pide con <see cref="TakePacked"/>.</summary>
    public static BitmapSource? Take(object owner, bool isThumb, int page, double zoom, int rotation)
    {
        for (var node = s_entries.First; node is not null; node = node.Next)
        {
            var e = node.Value;
            if (e.Owner != owner || e.IsThumb != isThumb || e.Page != page) continue;
            bool serves = Math.Abs(e.Zoom - zoom) < 0.001 && e.Rotation == rotation;
            if (serves && e.Image is null) return null;
            Drop(node);
            return serves ? e.Image : null;
        }
        return null;
    }

    /// <summary>Saca de la caché esa página comprimida, si sigue sirviendo. Descomprimirla toma unos milisegundos y se hace fuera del hilo de la ventana.</summary>
    public static PackedPage? TakePacked(object owner, int page, double zoom, int rotation)
    {
        for (var node = s_entries.First; node is not null; node = node.Next)
        {
            var e = node.Value;
            if (e.Owner != owner || e.IsThumb || e.Page != page) continue;
            Drop(node);
            return Math.Abs(e.Zoom - zoom) < 0.001 && e.Rotation == rotation ? e.Packed : null;
        }
        return null;
    }

    /// <summary>Olvida las imágenes de una pestaña (o solo de una de sus páginas) porque cambiaron o se cerró.</summary>
    public static void Invalidate(object owner, int page = -1)
    {
        Changes++;
        for (var node = s_entries.First; node is not null;)
        {
            var next = node.Next;
            if (node.Value.Owner == owner && (page < 0 || node.Value.Page == page)) Drop(node);
            node = next;
        }
    }

    /// <summary>Deja como mucho <paramref name="perOwner"/> bytes a cada pestaña que no se está mirando.</summary>
    public static void TrimInactive(long perOwner)
    {
        var kept = new Dictionary<object, long>();
        for (var node = s_entries.First; node is not null;)
        {
            var next = node.Next;
            var e = node.Value;
            if (!IsActive(e.Owner))
            {
                if (e is { IsThumb: false, Image: not null, Packed: not null }) OnlyPacked(e);
                long used = kept.GetValueOrDefault(e.Owner) + e.Bytes;
                if (used > perOwner) Drop(node); else kept[e.Owner] = used;
            }
            node = next;
        }
    }

    public static void Trim()
    {
        TrimKind(false, PageBudget);
        TrimKind(true, ThumbBudget);
    }

    private static void TrimKind(bool isThumb, long budget)
    {
        // Primero lo de otras pestañas (de lo más antiguo a lo más reciente), después lo de la pestaña activa.
        foreach (bool inactiveOnly in new[] { true, false })
        {
            for (var node = s_entries.Last; node is not null && (isThumb ? s_thumbBytes : s_pageBytes) > budget;)
            {
                var prev = node.Previous;
                if (node.Value.IsThumb == isThumb && (!inactiveOnly || !IsActive(node.Value.Owner))) Drop(node);
                node = prev;
            }
        }
    }

    private static void Drop(LinkedListNode<Entry> node)
    {
        if (node.Value.IsThumb) s_thumbBytes -= node.Value.Bytes; else s_pageBytes -= node.Value.Bytes;
        s_entries.Remove(node);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    /// <summary>Porcentaje de la RAM física del equipo en uso (0 si no se puede saber).</summary>
    public static int MemoryLoadPercent()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref status) ? (int)status.dwMemoryLoad : 0;
    }
}
