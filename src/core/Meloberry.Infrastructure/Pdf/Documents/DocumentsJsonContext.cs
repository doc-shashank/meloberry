using System.Text.Json.Serialization;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Infrastructure.Pdf.Documents;

[JsonSerializable(typeof(List<PdfPoint>))]
[JsonSerializable(typeof(IReadOnlyList<PdfPoint>))]
internal sealed partial class DocumentsJsonContext : JsonSerializerContext;
