using System.Collections;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using ThorPdf.Core.Ipc;
using Xunit;

namespace ThorPdf.Core.Tests;

/// <summary>
/// Un borrador guarda los pedidos tal como viajan al motor. Si uno cambia de forma, un borrador de la versión anterior se leería mal: esta prueba falla, y hay que subir <see cref="MessageCodec.ProtocolVersion"/>
/// además de anotar aquí la huella nueva. Así el viejo se rechaza en vez de aplicarse torcido.
/// </summary>
public class DraftFormatTests
{
    private static readonly Type[] Requests =
    [
        typeof(AddMarkupRequest), typeof(AddNoteRequest), typeof(AddInkRequest), typeof(AddShapeRequest), typeof(AddSignatureRequest), typeof(AddFreeTextRequest), typeof(EditFreeTextRequest),
        typeof(AddStampRequest), typeof(MoveAnnotationRequest), typeof(EditAnnotationRequest), typeof(AddReplyRequest), typeof(RecolorAnnotationRequest), typeof(SetStatesRequest), typeof(DeleteAnnotationRequest),
        typeof(SetFormFieldRequest), typeof(RotatePageRequest), typeof(ReplaceTextRequest), typeof(MoveTextRequest), typeof(AddTextRequest), typeof(AddImageRequest), typeof(AdjustImageRequest),
        typeof(PasteImageRequest), typeof(MoveImageRequest), typeof(ReplaceImageRequest),
    ];

    [Fact]
    public void TheShapeOfAChange_IsPinnedToTheProtocolVersion()
    {
        var all = new StringBuilder();
        foreach (var type in Requests)
        {
            byte[] bytes = (byte[])typeof(MessageCodec).GetMethod(nameof(MessageCodec.Encode), [type])!.Invoke(null, [Sample(type, "")])!;
            all.Append(type.Name).Append(' ').AppendLine(Convert.ToHexString(SHA256.HashData(bytes))[..16]);
        }
        var image = (PageImageInfo)Sample(typeof(PageImageInfo), "");
        all.Append("DeleteImage ").AppendLine(Convert.ToHexString(SHA256.HashData(MessageCodec.EncodeImageRef(1, image)))[..16]);
        string found = $"{MessageCodec.ProtocolVersion} {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(all.ToString().ReplaceLineEndings("\n"))))[..16]}";
        Assert.True(found == "1 038606D81C7209B8", $"Cambió la forma de un pedido (ahora «{found}»): suba ProtocolVersion.\n{all}");
    }

    /// <summary>Un ejemplo con todos sus datos puestos, y siempre el mismo.</summary>
    private static object Sample(Type type, string name)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return "ñ" + name;
        if (type == typeof(bool)) return true;
        if (type.IsEnum) return Enum.GetValues(type).Cast<object>().Last();
        if (type.IsPrimitive) return Convert.ChangeType(name.Length + 1, type, System.Globalization.CultureInfo.InvariantCulture);
        if (type.IsArray)
        {
            var array = Array.CreateInstance(type.GetElementType()!, 2);
            for (int i = 0; i < 2; i++) array.SetValue(Sample(type.GetElementType()!, name), i);
            return array;
        }
        if (type.IsAssignableTo(typeof(IEnumerable)) && type.IsGenericType) return Sample(type.GetGenericArguments()[0].MakeArrayType(), name);
        var create = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
        return create is null ? RuntimeHelpers.GetUninitializedObject(type) : create.Invoke([.. create.GetParameters().Select(p => Sample(p.ParameterType, p.Name!))]);
    }
}
