using System.Text.Json.Serialization;
using Meloberry.Application.Pdf.Configuration;

namespace Meloberry.Infrastructure.Pdf.Configuration;

[JsonSerializable(typeof(PdfDefaultsDto))]
internal sealed partial class DefaultsSettingsJsonContext : JsonSerializerContext;
