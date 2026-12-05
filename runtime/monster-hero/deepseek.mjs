/** Resolve locally source-built Harness core from the normal dsh installation. */
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const require=createRequire(new URL('../vendor/deepseek-harness/apps/cli/package.json',import.meta.url));
const load=name=>import(pathToFileURL(require.resolve(name)).href);
export const {LlmAdapter,LlmError,attributionHeaders,createUserMessage,projectOffloadedImages,offloadedImageText}=await load('@deepseek-ai/dsh-llm');
export const {installModelSelection}=await load('@deepseek-ai/dsh-agent');
export const {buildForkSeed}=await load('@deepseek-ai/dsh-session');
export const {McpClientHost}=await load('@deepseek-ai/dsh-mcp-client');
export const {parse:parseYaml}=createRequire(require.resolve('@deepseek-ai/dsh-skill-filesystem/package.json'))('yaml');
