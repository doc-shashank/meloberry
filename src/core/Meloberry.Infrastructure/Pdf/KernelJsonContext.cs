using System.Text.Json.Serialization;

namespace Meloberry.Infrastructure.Pdf;

[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
internal sealed partial class KernelJsonContext : JsonSerializerContext;
