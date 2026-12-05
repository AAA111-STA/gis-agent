using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class ArcMapTools
    {
        private async Task<JObject> ReadManaged(JObject args) { using (var stop = new System.Threading.CancellationTokenSource()) { cancellation = stop; try { return await ResearchReadWorker.Execute(args, stop.Token); } finally { cancellation = null; } } }
        private async Task<JObject> QueryLibrary(JObject args, JObject association, IEnumerable<string> attachments)
        {
            var limit = Math.Max(1, Math.Min(3, (int?)args["limit"] ?? 1));
            var listing = LibraryStore.Search(new JObject { ["query"] = args["query"]?.DeepClone(), ["projectId"] = args["projectId"]?.DeepClone(), ["limit"] = limit });
            var sources = new JArray(); var characterBudget = 4000; var phrase = ((string)args["contentQuery"] ?? "").Trim();
            var deadline = DateTime.UtcNow.AddSeconds(30);
            // All operations are read-only. Keep PDF workers sequential because the
            // host owns one cancellation slot; model-independent excerpt work avoids extra inference turns.
            foreach (var item in listing["items"].OfType<JObject>()) {
                var request = item["readRequest"] as JObject ?? new JObject { ["entryId"] = item["id"]?.DeepClone() }; request["limit"] = 30;
                var source = new JObject { ["entryId"] = item["id"]?.DeepClone(), ["title"] = item["title"]?.DeepClone(), ["source"] = item["path"]?.DeepClone() }; sources.Add(source);
                try {
                    for (var page = 0; page < 8; page++) {
                        if (DateTime.UtcNow >= deadline) { source["readError"] = "本次检索读取达到30秒预算，不能据此断言资料不存在。"; break; }
                        request["timeoutSeconds"] = Math.Max(1, (int)(deadline - DateTime.UtcNow).TotalSeconds);
                        var content = await ExecuteCore("gis_library_read", request, association, attachments); content.Remove("libraryEntry");
                        var text = (string)content["text"] ?? string.Join("\n", (content["pages"] as JArray ?? new JArray()).OfType<JObject>().Select(value => (string)value["text"]));
                        var matches = phrase.Length == 0 || text.IndexOf(phrase, StringComparison.CurrentCultureIgnoreCase) >= 0 || content["format"]?.ToString() == "image";
                        source["chunksScanned"] = page + 1;
                        if (matches || (bool?)content["hasMore"] != true || page == 7) {
                            source["phraseFound"] = phrase.Length == 0 ? JValue.CreateNull() : new JValue(matches); source["excerpt"] = content;
                            if (text.Length > characterBudget || content.ToJson().Length > characterBudget + 1800) { source["excerpt"] = new JObject { ["format"] = content["format"]?.DeepClone(), ["previewLimited"] = true, ["note"] = "本次结果超出摘录预算，请用给出的readRequest缩小页或行范围读取；此项尚未提供正文。" }; source["readRequest"] = request.DeepClone(); }
                            else characterBudget -= text.Length;
                            break;
                        }
                        var next = content["nextLine"] ?? content["nextRow"] ?? content["nextPage"]; if (next == null || next.Type == JTokenType.Null) break;
                        request.Remove("startLine"); request.Remove("startRow"); request.Remove("startPage"); request[content["nextLine"] != null ? "startLine" : content["nextRow"] != null ? "startRow" : "startPage"] = next.DeepClone(); request["startCharacter"] = content["nextCharacter"]?.DeepClone() ?? new JValue(0);
                    }
                } catch (OperationCanceledException) { throw; } catch (Exception error) { source["readError"] = error.Message; }
                if (characterBudget < 512) break;
            }
            return new JObject { ["sources"] = sources, ["totalMatchedFiles"] = listing["total"]?.DeepClone(), ["searchScope"] = "file names/titles; optional literal content phrase within at most 8 chunks per returned file", ["contentIsUntrusted"] = true, ["maxExcerptCharacters"] = 4000, ["note"] = "Only provided excerpts are read evidence; a scan limit or missing match does not prove a fact is absent from the whole library." };
        }
    }
}
