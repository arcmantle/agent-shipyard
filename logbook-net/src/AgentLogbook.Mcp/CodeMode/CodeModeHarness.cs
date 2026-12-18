namespace AgentLogbook.Mcp.CodeMode;

/// <summary>Native AOT-safe embedded JavaScript harness executed by <c>bun</c> or <c>node</c> inside an isolated <c>node:vm</c> context.</summary>
internal static class CodeModeHarness
{
	public const string Script = """
		"use strict";
		const vm = require("node:vm");
		const readline = require("node:readline");

		const pending = new Map();
		let nextId = 1;
		let finished = false;

		function writeLine(payload, onFlushed) {
		  const line = JSON.stringify(payload) + "\n";
		  if (onFlushed) {
		    process.stdout.write(line, onFlushed);
		  } else {
		    process.stdout.write(line);
		  }
		}

		function formatArg(value) {
		  if (typeof value === "string") return value;
		  if (value instanceof Error) return value.message;
		  if (value === null) return "null";
		  if (value === undefined) return "undefined";
		  if (typeof value === "object") {
		    try {
		      return JSON.stringify(value);
		    } catch {
		      return String(value);
		    }
		  }
		  return String(value);
		}

		function createConsole(entries) {
		  const levels = ["log", "info", "warn", "error", "debug"];
		  const target = Object.create(null);
		  for (const level of levels) {
		    target[level] = (...args) => {
		      entries.push({
		        level,
		        message: args.map(formatArg).join(" "),
		      });
		    };
		  }
		  return Object.freeze(target);
		}

		function hostCall(operation, args) {
		  return new Promise((resolve, reject) => {
		    const id = nextId++;
		    pending.set(id, { resolve, reject });
		    writeLine({
		      jsonrpc: "2.0",
		      id,
		      method: "call",
		      params: {
		        operation,
		        arguments: args === undefined ? null : args,
		      },
		    });
		  });
		}

		function createLogbook(operations) {
		  if (Array.isArray(operations) && operations.length > 0) {
		    const root = Object.create(null);
		    for (const op of operations) {
		      const dot = op.indexOf(".");
		      if (dot <= 0 || dot >= op.length - 1) continue;
		      const ns = op.slice(0, dot);
		      const method = op.slice(dot + 1);
		      if (!root[ns]) {
		        root[ns] = Object.create(null);
		      }
		      root[ns][method] = (args) => hostCall(op, args);
		    }
		    for (const ns of Object.keys(root)) {
		      Object.freeze(root[ns]);
		    }
		    return Object.freeze(root);
		  }

		  const namespaceCache = new Map();
		  return new Proxy(Object.create(null), {
		    get(_target, nsProp) {
		      if (typeof nsProp !== "string" || nsProp === "then" || nsProp === "toJSON") {
		        return undefined;
		      }
		      if (!namespaceCache.has(nsProp)) {
		        const nsProxy = new Proxy(Object.create(null), {
		          get(_nsTarget, methodProp) {
		            if (typeof methodProp !== "string" || methodProp === "then" || methodProp === "toJSON") {
		              return undefined;
		            }
		            const operation = nsProp + "." + methodProp;
		            return (args) => hostCall(operation, args);
		          },
		        });
		        namespaceCache.set(nsProp, nsProxy);
		      }
		      return namespaceCache.get(nsProp);
		    },
		  });
		}

		async function runExecute(params) {
		  const consoleEntries = [];
		  const capturedConsole = createConsole(consoleEntries);
		  const logbook = createLogbook(params.operations);

		  const sandbox = Object.assign(Object.create(null), {
		    console: capturedConsole,
		    logbook,
		    setTimeout,
		    clearTimeout,
		    queueMicrotask,
		    structuredClone,
		    URL,
		    URLSearchParams,
		    TextEncoder,
		    TextDecoder,
		    AbortController,
		    AbortSignal,
		    process: undefined,
		    Bun: undefined,
		    Deno: undefined,
		    require: undefined,
		    module: undefined,
		    exports: undefined,
		    __filename: undefined,
		    __dirname: undefined,
		    fetch: undefined,
		    fs: undefined,
		    XMLHttpRequest: undefined,
		    WebSocket: undefined,
		  });

		  const context = vm.createContext(sandbox);
		  const wrapped = "(async () => {\n" + String(params.code || "") + "\n})()";

		  try {
		    const script = new vm.Script(wrapped, { filename: "code-mode-script.js" });
		    const value = await script.runInContext(context, { timeout: params.timeoutMs });
		    finish({
		      ok: true,
		      value: value === undefined ? null : value,
		      console: consoleEntries,
		    });
		  } catch (err) {
		    const message = err && typeof err.message === "string" ? err.message : String(err);
		    const stack = err && typeof err.stack === "string" ? err.stack : null;
		    const isTimeout = Boolean(err && err.code === "ERR_SCRIPT_EXECUTION_TIMEOUT");
		    finish({
		      ok: false,
		      error: {
		        code: isTimeout ? "timeout" : "script_error",
		        message,
		        stack,
		      },
		      console: consoleEntries,
		    });
		  }
		}

		function finish(result) {
		  if (finished) return;
		  let line;
		  try {
		    line = JSON.stringify({
		      jsonrpc: "2.0",
		      method: "complete",
		      params: result,
		    }) + "\n";
		  } catch (err) {
		    const message = err && typeof err.message === "string" ? err.message : String(err);
		    const stack = err && typeof err.stack === "string" ? err.stack : null;
		    line = JSON.stringify({
		      jsonrpc: "2.0",
		      method: "complete",
		      params: {
		        ok: false,
		        error: {
		          code: "script_error",
		          message: "Failed to serialize script result: " + message,
		          stack,
		        },
		        console: Array.isArray(result && result.console) ? result.console : [],
		      },
		    }) + "\n";
		  }
		  finished = true;
		  process.stdout.write(line, () => process.exit(0));
		}

		process.stdin.setEncoding("utf8");
		const rl = readline.createInterface({ input: process.stdin, crlfDelay: Infinity });
		rl.on("line", (line) => {
		  if (!line) return;
		  let msg;
		  try {
		    msg = JSON.parse(line);
		  } catch {
		    return;
		  }
		  if (msg.method === "execute") {
		    runExecute(msg.params || {});
		    return;
		  }
		  if (msg.id !== undefined && pending.has(msg.id)) {
		    const waiter = pending.get(msg.id);
		    pending.delete(msg.id);
		    if (msg.error) {
		      waiter.reject(new Error(msg.error.message || "Host call failed"));
		    } else {
		      waiter.resolve(msg.result);
		    }
		  }
		});
		""";
}
