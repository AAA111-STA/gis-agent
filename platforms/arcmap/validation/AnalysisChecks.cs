using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class AnalysisChecks
    {
        internal static JObject ReleaseChecks(string folder)
        {
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var paths = typeof(ArcMapTools).GetMethod("NormalizeOutputCatalogPath", flags);
            var cases = new[] {
                new[] { "DERasterDataset", "F:/fixture/data.gdb/result", "F:/fixture/data.gdb/result" },
                new[] { "DEFeatureClass", "F:/fixture/data.gdb/transport/roads", "F:/fixture/data.gdb/transport/roads" },
                new[] { "DETable", "F:/fixture/server.sde/owner.table", "F:/fixture/server.sde/owner.table" },
                new[] { "DERasterDataset", "F:/fixture/result", "F:/fixture/result.tif" },
                new[] { "DEFeatureClass", "F:/fixture/result", "F:/fixture/result.shp" },
                new[] { "DETable", "F:/fixture/result", "F:/fixture/result.dbf" } };
            foreach (var item in cases) {
                var result = (string)paths.Invoke(null, new object[] { item[0], item[1], "F:/fixture" });
                if (result != item[2]) throw new Exception("Incorrect catalog output: " + result);
            }
            var derive = typeof(ArcMapTools).GetMethod("DeriveReclassExpectation", flags);
            var expected = (JObject)derive.Invoke(null, new object[] { "Reclassify_sa", new JObject { ["remap"] = "1 1;2 2;7 6;8 6" } });
            if ((int?)expected?["mapping"]?["to"]?[2] != 6 || (int?)expected?["mapping"]?["to"]?[0] != 1) throw new Exception("String remap did not produce exact mapping acceptance.");
            return new JObject { ["catalogCases"] = cases.Length, ["stringRemapDerived"] = true, ["portableAnalysis"] = Run(folder) };
        }

        internal static JObject Run(string folder)
        {
            var source = Path.Combine(folder, "source_4326.tif");
            if (!File.Exists(source)) throw new FileNotFoundException("Create the isolated raster fixture before this check.", source);
            return Task.Run(async () => {
                var output = Path.Combine(folder, "projected_32648.tif");
                var projected = await GeoprocessWorker.Execute(new JObject { ["engine"] = "gdal", ["tool"] = "gis_project_raster",
                    ["source"] = source, ["output"] = output, ["targetWkid"] = 32648, ["resampling"] = "near" }, CancellationToken.None);
                var validation = await ArcMapTools.ValidateOutput(new JObject { ["path"] = output, ["reference"] = source,
                    ["resampling"] = "near", ["expected"] = new JObject { ["wkid"] = 32648 } }, CancellationToken.None);
                if ((string)validation["status"] != "passed" || (int?)validation["details"]?["sample"]?["tested"] < 10)
                    throw new InvalidOperationException("Actual worker reprojection failed pixel validation: " + validation);
                var record = new JObject { ["id"] = Guid.NewGuid().ToString("N"), ["status"] = "passed",
                    ["request"] = new JObject { ["engine"] = "gdal", ["source"] = source, ["output"] = output, ["targetWkid"] = 32648, ["tool"] = "gis_project_raster" },
                    ["password"] = "private-fixture-secret",
                    ["result"] = projected, ["validation"] = validation, ["inputs"] = AnalysisRecords.Inputs(new JObject { ["source"] = source }) };
                var path = AnalysisRecords.Save(record); var restored = AnalysisRecords.Read(new JObject { ["id"] = record["id"] });
                if (restored.ToString().Contains("private-fixture-secret")) throw new InvalidOperationException("A credential leaked into processing records.");
                if (restored["inputs"]?.First?["sha256"] == null) throw new InvalidOperationException("Input content identity was not recorded.");
                var original = File.ReadAllText(path); File.WriteAllText(path, original.Replace("gis_project_raster", "altered_operation"));
                var detected = false; try { AnalysisRecords.Read(new JObject { ["id"] = record["id"] }); } catch (IOException) { detected = true; }
                if (!detected) throw new InvalidOperationException("Edited native processing record was trusted.");
                File.WriteAllText(path, original);
                var manifest = AnalysisRecords.Export((string)record["id"]);
                var replayedPath = Path.Combine(folder, "reproduced_32648.tif");
                using (var replay = Process.Start(new ProcessStartInfo((string)manifest["controllerPython"], "\"" + (string)manifest["replayScript"] + "\" \"" + (string)manifest["manifest"] + "\" --output \"" + replayedPath + "\" --run") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })) {
                    var stdout = replay.StandardOutput.ReadToEnd(); var stderr = replay.StandardError.ReadToEnd();
                    if (!replay.WaitForExit(30000) || replay.ExitCode != 0) throw new InvalidOperationException("Real replay failed: " + stderr + stdout);
                }
                var replayValidation = await ArcMapTools.ValidateOutput(new JObject { ["path"] = replayedPath, ["reference"] = source, ["resampling"] = "near", ["expected"] = new JObject { ["wkid"] = 32648 } }, CancellationToken.None);
                if ((string)replayValidation["status"] != "passed") throw new InvalidOperationException("Reproduced output did not pass actual pixel validation.");
                using (var stop = new CancellationTokenSource()) {
                    stop.Cancel(); var cancelled = false;
                    try { await GeoprocessWorker.Execute(new JObject { ["engine"] = "gdal", ["action"] = "validate", ["source"] = source }, stop.Token); }
                    catch (OperationCanceledException) { cancelled = true; }
                    if (!cancelled) throw new InvalidOperationException("Cancelled GIS validation unexpectedly ran.");
                }
                return new JObject { ["passed"] = true, ["actualPortableWorker"] = true, ["actualArcMapHost"] = false,
                    ["validation"] = validation, ["record"] = path, ["inputHashRecorded"] = true,
                    ["secretOmitted"] = true, ["editedRecordRejected"] = true, ["cancelRespected"] = true,
                    ["actualReplayExecuted"] = true, ["replayedPixelsValidated"] = true, ["replayManifest"] = manifest["manifest"] };
            }).GetAwaiter().GetResult();
        }
    }
}
