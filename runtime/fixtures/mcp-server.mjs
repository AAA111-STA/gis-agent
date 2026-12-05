// Local deterministic MCP fixture; never connects to user GIS or external data.
let buffer = '';
process.stdin.setEncoding('utf8').on('data', chunk => {
  const lines = (buffer + chunk).split('\n'); buffer = lines.pop();
  for (const line of lines) {
    const request = JSON.parse(line);
    if (request.id === undefined) continue;
    let result;
    if (request.method === 'initialize') result = { protocolVersion: request.params.protocolVersion,
      capabilities: { tools: {} }, serverInfo: { name: 'gis-fixture', version: '1' } };
    else if (request.method === 'tools/list') result = { tools: [{ name: 'echo', description: 'Echo a fixture value',
      inputSchema: { type: 'object', properties: { value: { type: 'string' } }, required: ['value'] } }] };
    else if (request.method === 'tools/call') result = { content: [{ type: 'text', text: 'MCP: ' + request.params.arguments.value }] };
    else if (request.method === 'ping') result = {};
    else { process.stdout.write(JSON.stringify({ jsonrpc: '2.0', id: request.id, error: { code: -32601, message: 'Unknown method' } }) + '\n'); continue; }
    process.stdout.write(JSON.stringify({ jsonrpc: '2.0', id: request.id, result }) + '\n');
  }
});
