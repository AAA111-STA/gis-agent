using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class JsonText
    {
        // ArcMap may already have loaded a 13.x patch without ToString(Formatting).
        // The converter-array overload is present in those assemblies too.
        internal static string ToJson(this JToken value, Formatting formatting = Formatting.None)
            => value.ToString(formatting, Array.Empty<JsonConverter>());
    }
}
