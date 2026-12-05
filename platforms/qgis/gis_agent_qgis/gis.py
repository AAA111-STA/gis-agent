import os
import re
from pathlib import Path

from qgis.core import (
    Qgis,
    QgsApplication,
    QgsDataSourceUri,
    QgsMapLayer,
    QgsProcessing,
    QgsProcessingAlgRunnerTask,
    QgsProcessingAlgorithm,
    QgsProcessingContext,
    QgsProcessingFeedback,
    QgsProcessingParameterEnum,
    QgsProcessingUtils,
    QgsProject,
    QgsProviderRegistry,
    QgsRasterLayer,
    QgsVectorLayer,
)


DATA_SUFFIXES = set(
    ".shp .gpkg .gdb .sqlite .db .geojson .json .kml .kmz .fgb .parquet "
    ".tif .tiff .vrt .img .asc .bil .nc .hdf .h5 .grd .jp2 .zarr .gml "
    ".csv .tsv .xlsx .xls .dbf .qgs .qgz .las .laz .model3".split()
)
DB_SUFFIXES = {".gdb", ".gpkg", ".sqlite", ".db"}
DB_PROVIDERS = ("postgres", "spatialite", "mssql", "oracle", "hana")
PROJECT_SCOPE = "GISAgent"


def describe_fields(**properties):
    return {"type": "object", "properties": properties, "additionalProperties": False}


def tool(name, description, required=(), **properties):
    schema = describe_fields(**properties)
    if required:
        schema["required"] = list(required)
    return {"name": name, "description": description, "parameters": schema}


STRING = {"type": "string"}
LIMIT = {"type": "integer", "minimum": 1, "maximum": 200}
OFFSET = {"type": "integer", "minimum": 0}
TOOLS = [
    tool("qgis_get_project", "Read the current QGIS project and its layers. "
         "Layer IDs can be used as Processing inputs.", offset=OFFSET, limit=LIMIT),
    tool("qgis_list_data", "List GIS files in the linked research folder and identify "
         "geodatabases. A relative subdirectory can be selected.",
         subdirectory=STRING, offset=OFFSET, limit=LIMIT),
    tool("qgis_inspect_database", "List data objects in a local FileGDB, GeoPackage or "
         "SpatiaLite database, or a named QGIS database connection.",
         path=STRING, provider=STRING, connection=STRING, schema=STRING, offset=OFFSET, limit=LIMIT),
    tool("qgis_find_algorithms", "Find available QGIS Processing algorithms. "
         "Search by display name, keyword or exact provider ID such as gdal:warpreproject.",
         query=STRING, provider=STRING, offset=OFFSET, limit=LIMIT),
    tool("qgis_describe_algorithm", "Read the exact parameter names, types, defaults "
         "and outputs before running a QGIS Processing algorithm.", ("algorithm",), algorithm=STRING),
    tool("qgis_run_algorithm", "Run a QGIS Processing algorithm with its documented "
         "parameters. Prefer layer IDs for map inputs and TEMPORARY_OUTPUT for intermediate "
         "outputs. Returns produced paths and map layer IDs for follow-up steps.",
         ("algorithm", "parameters"), algorithm=STRING, parameters={"type": "object"},
         add_to_map={"type": "boolean", "default": True}),
]


def redact(value):
    value = QgsDataSourceUri.removePassword(str(value))
    value = re.sub(r"(?i)(https?://)[^/\s]+:[^@\s/]+@", r"\1", value)
    return re.sub(
        r"(?i)(\b(?:password|passwd|token|api[_-]?key|access[_-]?token|secret|signature|"
        r"x-amz-[\w-]+|username|user|authcfg|authorization)=)(?:'[^']*'|\"[^\"]*\"|[^&|\s]+)",
        r"\1[redacted]", value,
    )


def json_value(value):
    if value is None or isinstance(value, (bool, int)):
        return value
    if isinstance(value, float):
        return value if abs(value) < float("inf") else None
    if isinstance(value, str):
        return redact(value)
    if isinstance(value, dict):
        return {str(key): json_value(item) for key, item in value.items()}
    if isinstance(value, (list, tuple)):
        return [json_value(item) for item in value]
    return redact(value)


def page(items, offset=0, limit=50):
    offset = max(0, int(offset))
    size = max(1, min(200, int(limit)))
    end = offset + size
    return {
        "items": items[offset:end],
        "total": len(items),
        "nextOffset": end if end < len(items) else None,
    }


def layer_details(layer):
    record = {
        "id": layer.id(),
        "name": layer.name(),
        "source": redact(layer.source()),
        "provider": layer.providerType(),
        "type": layer.type().name,
        "crs": layer.crs().authid() or layer.crs().description() or None,
        "valid": layer.isValid(),
    }
    if isinstance(layer, QgsVectorLayer):
        record["fields"] = [{"name": field.name(), "type": field.typeName()} for field in layer.fields()]
    if isinstance(layer, QgsRasterLayer):
        extent = layer.extent()
        record.update(width=layer.width(), height=layer.height(), bands=layer.bandCount(),
                      extent=[extent.xMinimum(), extent.yMinimum(), extent.xMaximum(), extent.yMaximum()])
    return record


class ProcessingJob:
    def __init__(self, algorithm, parameters, project):
        self.algorithm = algorithm
        self.parameters = parameters
        self.context = QgsProcessingContext()
        self.context.setProject(project)
        self.feedback = QgsProcessingFeedback()
        self.context.setFeedback(self.feedback)
        self.task = None

    def cancel(self):
        if self.task:
            self.task.cancel()
        else:
            self.feedback.cancel()


class QgisTools:
    def __init__(self, iface):
        self.iface = iface
        self.project = QgsProject.instance()
        self.providers = QgsProviderRegistry.instance()
        self.jobs = {}
        self.generation = 0
        self.project.cleared.connect(self.project_cleared)

    def project_cleared(self):
        self.generation += 1
        self.cancel()

    def close(self):
        self.project.cleared.disconnect(self.project_cleared)
        self.project_cleared()

    def research_root(self):
        return self.project.readEntry(PROJECT_SCOPE, "/researchRoot", "")[0]

    def set_research_root(self, path):
        if path:
            self.project.writeEntry(PROJECT_SCOPE, "/researchRoot", str(Path(path).resolve()))
        else:
            self.project.removeEntry(PROJECT_SCOPE, "/researchRoot")
        self.project.setDirty(True)

    def databases(self):
        paths = {}
        for layer in self.project.mapLayers().values():
            parts = self.providers.decodeUri(layer.providerType(), layer.source())
            candidate = parts.get("path") or parts.get("dbname")
            if candidate:
                match = re.match(r"(?i)^(.+?\.gdb)(?:[/\\]|$)", candidate)
                path = Path(match[1] if match else candidate)
                if path.suffix.lower() in DB_SUFFIXES and path.exists():
                    paths[str(path.resolve())] = path.suffix.lower().lstrip(".")
        return [{"path": path, "format": kind} for path, kind in sorted(paths.items())]

    def saved_connections(self):
        connections = []
        for key in DB_PROVIDERS:
            metadata = self.providers.providerMetadata(key)
            if metadata:
                connections.extend({"provider": key, "connection": name} for name in metadata.connections())
        return connections

    def snapshot(self, offset=0, limit=50):
        active = self.iface.activeLayer()
        layers = self.project.layerTreeRoot().layerOrder()
        filename = self.project.fileName()
        return {
            "projectFile": redact(filename) if filename else "",
            "projectTitle": self.project.title() or (Path(filename).stem if filename else ""),
            "projectCrs": self.project.crs().authid(),
            "researchRoot": self.research_root(),
            "geodatabases": self.databases(),
            "databaseConnections": self.saved_connections(),
            "activeLayerId": active.id() if active else None,
            "activeLayer": layer_details(active) if active else None,
            "layers": page([layer_details(layer) for layer in layers], offset, limit),
        }

    def list_data(self, subdirectory="", offset=0, limit=50):
        root = self.research_root()
        if not root:
            return {"researchRoot": "", **page([], offset, limit)}
        root = Path(root).resolve()
        selected = (root / subdirectory).resolve()
        if not selected.is_relative_to(root) or not selected.is_dir():
            raise ValueError("子目录不存在，或超出关联的科研目录。")
        items = []
        unreadable = []
        for folder, dirs, files in os.walk(selected, onerror=lambda error: unreadable.append(str(error))):
            dirs[:] = sorted(name for name in dirs if not name.startswith(".")
                             and (Path(folder) / name).resolve().is_relative_to(root))
            for name in sorted(list(dirs) + files):
                if name.startswith("."):
                    continue
                path = Path(folder) / name
                if path.suffix.lower() in DATA_SUFFIXES:
                    if name in dirs:
                        dirs.remove(name)
                    if path.resolve().is_relative_to(root):
                        items.append({"path": str(path), "format": path.suffix.lower().lstrip(".")})
        return {"researchRoot": str(root), "unreadable": unreadable[:10], **page(items, offset, limit)}

    def inspect_database(self, path="", provider="", connection="", schema="", offset=0, limit=50):
        if path:
            database = Path(path).resolve()
            if database.suffix.lower() not in DB_SUFFIXES or not database.exists():
                raise ValueError("请输入存在的 FileGDB、GeoPackage 或 SQLite 数据库路径。")
            sublayers = self.providers.querySublayers(str(database))
            items = [
                {"name": item.name(), "provider": item.providerKey(), "type": item.type().name,
                 "source": redact(item.uri())}
                for item in sublayers
            ]
            selected = page(items, offset, limit)
            for row, detail in zip(selected["items"], sublayers[max(0, offset):]):
                layer = detail.toLayer(detail.LayerOptions(self.project.transformContext()))
                if layer and layer.isValid():
                    row["crs"] = layer.crs().authid() or layer.crs().description() or None
            return {"path": str(database), **selected}
        metadata = self.providers.providerMetadata(provider) if provider in DB_PROVIDERS else None
        source = metadata.connections().get(connection) if metadata else None
        if source is None:
            raise ValueError("请输入已存在的 QGIS 数据库连接名称和提供程序。")
        schemas = source.schemas() if source.capabilities() & source.Schemas else []
        if schemas and not schema:
            return {"provider": provider, "connection": connection, "schemas": schemas}
        tables = source.tables(schema)
        items = [{"name": table.tableName(), "schema": table.schema(),
                  "geometryColumn": table.geometryColumn(),
                  "crs": [column.crs.authid() for column in table.geometryColumnTypes()]}
                 for table in tables]
        return {"provider": provider, "connection": connection, **page(items, offset, limit)}

    def find_algorithms(self, query="", provider="", offset=0, limit=50):
        terms = query.casefold().split()
        items = []
        for algorithm in QgsApplication.processingRegistry().algorithms():
            if not self.supported(algorithm):
                continue
            prefix = algorithm.id().split(":", 1)[0]
            if provider and provider.casefold() != prefix.casefold():
                continue
            index = " ".join([algorithm.id(), algorithm.displayName(), algorithm.group(), *algorithm.tags()])
            if all(term in index.casefold() for term in terms):
                items.append({"id": algorithm.id(), "name": algorithm.displayName(), "group": algorithm.group()})
        return page(sorted(items, key=lambda item: item["id"]), offset, limit)

    @staticmethod
    def supported(algorithm):
        flags = algorithm.flags()
        return not flags & Qgis.ProcessingAlgorithmFlag.Deprecated

    def get_algorithm(self, identifier):
        algorithm = QgsApplication.processingRegistry().algorithmById(identifier)
        if not algorithm or not self.supported(algorithm):
            raise ValueError(f"当前 Processing 注册表中没有可用算法：{identifier}")
        return algorithm

    def describe_algorithm(self, algorithm):
        algorithm = self.get_algorithm(algorithm)
        parameters = []
        for definition in algorithm.parameterDefinitions():
            record = {
                "name": definition.name(), "type": definition.type(),
                "description": definition.description(), "help": definition.help(),
                "optional": bool(definition.flags() & definition.FlagOptional),
                "default": json_value(definition.defaultValue()),
                "destination": definition.isDestination(),
            }
            if isinstance(definition, QgsProcessingParameterEnum):
                record["options"] = definition.options()
                record["allowMultiple"] = definition.allowMultiple()
            if definition.isDestination():
                record["defaultExtension"] = getattr(definition, "defaultFileExtension", lambda: "")()
            parameters.append(record)
        return {
            "id": algorithm.id(), "name": algorithm.displayName(), "help": algorithm.shortHelpString(),
            "parameters": parameters,
            "outputs": [{"name": output.name(), "type": output.type(), "description": output.description()}
                        for output in algorithm.outputDefinitions()],
        }

    def cancel(self):
        for job in list(self.jobs.values()):
            job.cancel()

    def run_algorithm(self, call_id, reply, algorithm, parameters, add_to_map=True):
        algorithm = self.get_algorithm(algorithm)
        values = dict(parameters)
        definitions = {item.name(): item for item in algorithm.parameterDefinitions()}
        unknown = set(values) - set(definitions)
        if unknown:
            raise ValueError(f"算法 {algorithm.id()} 未定义参数：{', '.join(sorted(unknown))}")
        job = ProcessingJob(algorithm, values, self.project)
        for name, definition in definitions.items():
            if not definition.isDestination():
                continue
            destination = values.get(name)
            if not destination and not definition.flags() & definition.FlagOptional:
                values[name] = QgsProcessing.TEMPORARY_OUTPUT
            if destination and destination != QgsProcessing.TEMPORARY_OUTPUT:
                if not isinstance(destination, str):
                    raise ValueError(f"{name} 需要新文件的绝对路径或 TEMPORARY_OUTPUT。")
                if destination.casefold().startswith("memory:"):
                    continue
                output = Path(destination)
                if not output.is_absolute() or not output.parent.is_dir():
                    raise ValueError(f"{name} 需要现有目录中的绝对路径：{destination}")
                if output.exists():
                    raise ValueError(f"输出路径已存在，请指定新路径：{destination}")
        valid, message = algorithm.checkParameterValues(values, job.context)
        if not valid:
            raise ValueError(message or f"{algorithm.id()} 参数无效。")
        generation = self.generation
        self.jobs[call_id] = job

        def done(success, results):
            self.jobs.pop(call_id, None)
            job.task = None
            log = redact(job.feedback.textLog())[-5000:]
            if job.feedback.isCanceled() or generation != self.generation:
                reply({"error": "Processing 已取消或当前工程已更换。"}, True)
                return
            if not success:
                reply({"error": f"{algorithm.id()} 执行失败。", "log": log}, True)
                return
            try:
                reply(self.collect_results(job, results, add_to_map, log), False)
            except Exception as error:
                reply({"error": redact(error)}, True)

        if algorithm.flags() & QgsProcessingAlgorithm.FlagNoThreading:
            try:
                results, success = algorithm.run(values, job.context, job.feedback)
            except Exception as error:
                self.jobs.pop(call_id, None)
                raise ValueError(f"{algorithm.id()} 执行失败：{redact(error)}") from error
            done(success, results)
            return
        try:
            task = QgsProcessingAlgRunnerTask(algorithm, values, job.context, job.feedback)
            job.task = task
            dependent = set()
            for value in values.values():
                for item in value if isinstance(value, list) else [value]:
                    if isinstance(item, str) and (layer := self.project.mapLayer(item)):
                        dependent.add(layer)
            task.setDependentLayers(list(dependent))
            task.executed.connect(done)
            QgsApplication.taskManager().addTask(task)
        except Exception:
            self.jobs.pop(call_id, None)
            raise

    def collect_results(self, job, results, add_to_map, log):
        output_types = {item.name(): item.type() for item in job.algorithm.outputDefinitions()}
        layer_types = {"outputVector", "outputRaster", "outputMultipleLayers",
                       "outputPointCloud", "outputMesh", "outputMapLayer", "outputVectorTile"}
        loaded = []

        def convert(name, value):
            if isinstance(value, (list, tuple)):
                return [convert(name, item) for item in value]
            if output_types.get(name) not in layer_types:
                return json_value(value)
            if isinstance(value, QgsMapLayer):
                layer = value
            elif isinstance(value, str):
                layer = job.context.takeResultLayer(value)
                if layer is None and add_to_map:
                    existing = self.project.mapLayer(value)
                    if existing:
                        return layer_details(existing)
                    layer = QgsProcessingUtils.mapLayerFromString(value, job.context)
                    if layer:
                        layer = job.context.takeResultLayer(layer.id()) or layer
            else:
                layer = None
            if layer is None or not layer.isValid():
                return json_value(value)
            if add_to_map and self.project.mapLayer(layer.id()) is None:
                layer.setName(f"{job.algorithm.displayName()} · {name}")
                self.project.addMapLayer(layer)
                loaded.append(layer_details(layer))
            if add_to_map:
                return layer_details(layer)
            return redact(layer.source())

        outputs = {name: convert(name, value) for name, value in results.items()}
        return {"algorithm": job.algorithm.id(), "outputs": outputs, "addedLayers": loaded, "log": log}

    def dispatch(self, call_id, name, arguments, reply):
        handlers = {
            "qgis_get_project": self.snapshot,
            "qgis_list_data": self.list_data,
            "qgis_inspect_database": self.inspect_database,
            "qgis_find_algorithms": self.find_algorithms,
            "qgis_describe_algorithm": self.describe_algorithm,
        }
        try:
            if not isinstance(arguments, dict):
                raise TypeError("Processing 工具参数必须为 JSON 对象。")
            if name == "qgis_run_algorithm":
                self.run_algorithm(call_id, reply, **arguments)
            else:
                reply(handlers[name](**arguments), False)
        except Exception as error:
            reply({"error": redact(error)}, True)
