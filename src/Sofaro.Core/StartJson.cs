using System.Text.Json.Serialization;

namespace Sofaro.Core;

// Everything the first screen reads. Generated at build time, because building the same
// readers by reflection costs every start about 30 ms. The file formats stay the same.
[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(Game[]))]
[JsonSerializable(typeof(SessionFiles.SessionRow))]
[JsonSerializable(typeof(SessionFiles.EventRow))]
internal sealed partial class StrictJson : JsonSerializerContext;

[JsonSerializable(typeof(Selection))]
internal sealed partial class PlainJson : JsonSerializerContext;
