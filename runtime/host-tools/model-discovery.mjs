/** Explain network connection failures without exposing credentials or URL queries. */
export function modelConnectionError(error, address) {
  if (error.message !== 'fetch failed') return error;
  const code = error.cause?.code ?? error.cause?.errors?.[0]?.code;
  const reason = { ECONNREFUSED: '服务未启动，或该端口没有模型服务',
    ENOTFOUND: '无法解析服务地址', EAI_AGAIN: '服务地址暂时无法解析',
    ETIMEDOUT: '连接超时', UND_ERR_CONNECT_TIMEOUT: '连接超时',
    ECONNRESET: '连接中断', UND_ERR_SOCKET: '连接中断' }[code] ?? '网络连接失败';
  const target=new URL(address),local=/^(?:localhost|127\.|\[?::1\]?$|10\.|192\.168\.|172\.(?:1[6-9]|2\d|3[01])\.)/i.test(target.hostname);
  const proxyEnabled=process.execArgv.includes('--use-env-proxy')||['1','true'].includes(process.env.NODE_USE_ENV_PROXY?.toLowerCase());
  const proxyConfigured=proxyEnabled&&Boolean(process.env.HTTPS_PROXY||process.env.https_proxy||process.env.HTTP_PROXY||process.env.http_proxy);
  const action=proxyConfigured?'当前使用代理连接，请在插件网络设置中检查代理线路，或切换为直连后重试。'
    :local?'请确认本地模型服务已启动，并检查服务地址和端口。':'请检查网络连接、服务地址与服务商状态后重试。';
  return new Error('无法连接模型服务（' + target.origin + '）：' + reason + '。'+action, { cause: error });
}

export function serviceUrl(input) {
  let url;
  try { url = new URL(input); } catch { throw new Error('请填写完整的模型服务地址。'); }
  if (!['http:', 'https:'].includes(url.protocol) || url.username || url.password || url.search || url.hash)
    throw new Error('服务地址须为 HTTP(S) 地址，密钥请填在密钥栏。');
  url.pathname = url.pathname.replace(/\/(?:chat\/completions|responses|messages)\/?$/, '').replace(/\/+$/, '');
  return url;
}

export function modelHeaders(value) {
  if(value===undefined)return {};
  if(value===null||typeof value!=='object'||Array.isArray(value)||Object.keys(value).length>32)throw new Error('模型请求头须为最多32项的对象。');
  for(const [name,content] of Object.entries(value))if(!/^[A-Za-z0-9!#$%&'*+.^_`|~-]+$/.test(name)||typeof content!=='string'||content.length>4096||/[\r\n]/.test(content)||/^(?:authorization|proxy-authorization|cookie|host)$/i.test(name))throw new Error('模型请求头无效；认证密钥请使用专用密钥栏。');
  return {...value};
}

export async function discoverModels(model, signal) {
  const base = serviceUrl(model.baseUrl), api = model.api || 'openai-completions';
  const local = model.serviceType === 'local' && model.localEngine !== 'compatible';
  const headers = { ...modelHeaders(model.headers), Accept: 'application/json' };
  if (model.apiKey) {
    if (api === 'anthropic-messages') headers['x-api-key'] = model.apiKey;
    else if (api === 'google-generative-ai') headers['x-goog-api-key'] = model.apiKey;
    else headers.Authorization = 'Bearer ' + model.apiKey;
  }
  if (api === 'anthropic-messages') headers['anthropic-version'] = '2023-06-01';
  let url = new URL(base);
  url.pathname = local ? url.pathname.replace(/\/v1$/, '').replace(/\/api$/, '') + '/api/tags'
    : url.pathname + '/models';
  const models = new Map(); let pages = 0;
  do {
    let response;
    try {
      response = await fetch(url, { headers, redirect: 'error', signal: AbortSignal.any([signal ?? new AbortController().signal, AbortSignal.timeout(15000)]) });
    } catch (error) { throw modelConnectionError(error, url); }
    if (!response.ok) {
      // Do not echo response bodies: proxies sometimes include keys in errors.
      throw new Error(response.status === 401 || response.status === 403 ? '密钥无效或没有读取模型列表的权限。'
        : response.status === 404 || response.status === 405 ? '此服务没有提供模型列表接口，可手动填写模型 ID。'
          : '读取模型列表失败（HTTP ' + response.status + '）。可稍后刷新或手动填写。');
    }
    const chunks = []; let bytes = 0;
    for await (const chunk of response.body) {
      bytes += chunk.length;
      if (bytes > 4 * 1024 * 1024) { await response.body.cancel().catch(() => {}); throw new Error('模型列表响应过大。'); }
      chunks.push(chunk);
    }
    let value;
    try { value = JSON.parse(Buffer.concat(chunks).toString('utf8')); }
    catch { throw new Error('服务未返回 JSON 模型列表，可手动填写模型 ID。'); }
    const entries = local ? value.models : value.data ?? value.models;
    if (!Array.isArray(entries)) throw new Error('无法识别此服务的模型列表，可手动填写模型 ID。');
    for (const item of entries) {
      const id = local ? item.model ?? item.name : item.id ?? item.name;
      if (typeof id !== 'string' || !id.trim() || id.length > 1024) continue;
      // Keep relay aliases exactly as returned. Display names never rewrite IDs.
      if (!models.has(id)) models.set(id, { id, displayName: item.display_name ?? item.displayName ?? id,
        status: 'untested', ...(local && { size: item.size, details: item.details }) });
      if (models.size > 10000) throw new Error('模型数量超过 10000，请手动填写模型 ID。');
    }
    let next;
    if (api === 'anthropic-messages' && value.has_more && value.last_id) next = ['after_id', value.last_id];
    if (api === 'google-generative-ai' && value.nextPageToken) next = ['pageToken', value.nextPageToken];
    if (!next) break;
    url = new URL(url); url.searchParams.set(...next);
    if (++pages >= 10) throw new Error('模型列表分页过多，请手动填写或按服务说明配置。');
  } while (true);
  return { models: [...models.values()].sort((a, b) => a.id.localeCompare(b.id)), baseUrl: base.href.replace(/\/$/, '') };
}
