// Extract readable public HTML and actual links without executing page scripts.
function decode(value) {
  return value.replace(/&(#x[\da-f]+|#\d+|amp|lt|gt|quot|apos|nbsp);/gi, (_entity, name) => {
    if (name[0] !== '#') return { amp: '&', lt: '<', gt: '>', quot: '"', apos: "'", nbsp: ' ' }[name.toLowerCase()];
    const code = name[1].toLowerCase() === 'x' ? parseInt(name.slice(2), 16) : parseInt(name.slice(1), 10);
    return code > 0 && code <= 0x10ffff ? String.fromCodePoint(code) : '';
  });
}

/** Retry one pre-response connection reset for an idempotent public GET. */
export async function fetchPublic(url, options) {
  try { return await fetch(url, options); }
  catch (error) {
    if (options.signal?.aborted || !['ECONNRESET', 'ETIMEDOUT', 'UND_ERR_CONNECT_TIMEOUT'].includes(error.cause?.code)) throw error;
    await new Promise(resolve => setTimeout(resolve, 250)); options.signal?.throwIfAborted();
    return fetch(url, options);
  }
}

/** Return document text and bounded HTTP links; all returned content remains untrusted. */
export function readableHtml(html, baseUrl) {
  const title = decode((html.match(/<title\b[^>]*>([\s\S]*?)<\/title>/i)?.[1] ?? '').replace(/<[^>]*>/g, '')).trim();
  const cleaned = html.replace(/<!--[\s\S]*?-->/g, '').replace(/<(script|style|svg)\b[^>]*>[\s\S]*?<\/\1\s*>/gi, '');
  const links = [], seen = new Set();
  for (const match of cleaned.matchAll(/<a\b[^>]*href\s*=\s*(?:"([^"]*)"|'([^']*)')[^>]*>([\s\S]*?)<\/a>/gi)) {
    let url; try { url = new URL(decode(match[1] ?? match[2]), baseUrl); } catch { continue; }
    if (!['http:', 'https:'].includes(url.protocol) || url.username || url.password || seen.has(url.href)) continue;
    const label = decode(match[3].replace(/<[^>]*>/g, ' ')).replace(/\s+/g, ' ').trim();
    if (!label) continue; seen.add(url.href); links.push({ title: label.slice(0, 180), url: url.href });
    if (links.length >= 80) break;
  }
  const main = cleaned.match(/<main\b[^>]*>([\s\S]*?)<\/main>/i)?.[1] ?? cleaned.replace(/<head\b[^>]*>[\s\S]*?<\/head>/i, '');
  const text = decode(main.replace(/<\/?(?:p|div|section|article|h[1-6]|li|tr|br|table)\b[^>]*>/gi, '\n').replace(/<[^>]*>/g, ' '))
    .split(/\r?\n/).map(line => line.replace(/[\t ]+/g, ' ').trim()).filter(Boolean).join('\n');
  return { title, text, links, ...(text.length < 1500 && /verify.{0,30}human|enable javascript and cookies|checking your browser/i.test(text) &&
    { accessLimited: true, message: '收到验证页面，没有读到目标正文。请尝试其他公开来源，不能据此推断内容不存在。' }) };
}
