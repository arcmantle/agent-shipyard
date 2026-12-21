/**
 * Self-contained JavaScript runtime helpers injected as `CanvasKit` into every
 * Theme Studio canvas backdrop worker. Keep ambient declarations in sync with
 * `theme-studio/animations/canvas-types.d.ts` and `Arcmantle.ThemeStudio` `CanvasScriptTypes`.
 */
export const CANVAS_KIT_WORKER_SOURCE = `
	const __CanvasKit = (function () {
		function clamp01(value) {
			return value < 0 ? 0 : value > 1 ? 1 : value;
		}

		function lerp(a, b, t) {
			return a + (b - a) * t;
		}

		function lerpRgb(a, b, t) {
			const k = clamp01(t);
			return [lerp(a[0], b[0], k), lerp(a[1], b[1], k), lerp(a[2], b[2], k)];
		}

		function parseCssColor(raw, fallback) {
			if (!raw) return fallback;
			const s = String(raw).trim();
			if (s.startsWith('#')) {
				const hex = s.slice(1);
				if (hex.length === 3 || hex.length === 4) {
					const r = parseInt(hex[0] + hex[0], 16);
					const g = parseInt(hex[1] + hex[1], 16);
					const b = parseInt(hex[2] + hex[2], 16);
					if (!Number.isNaN(r) && !Number.isNaN(g) && !Number.isNaN(b)) {
						return [r / 255, g / 255, b / 255];
					}
				} else if (hex.length === 6 || hex.length === 8) {
					const r = parseInt(hex.slice(0, 2), 16);
					const g = parseInt(hex.slice(2, 4), 16);
					const b = parseInt(hex.slice(4, 6), 16);
					if (!Number.isNaN(r) && !Number.isNaN(g) && !Number.isNaN(b)) {
						return [r / 255, g / 255, b / 255];
					}
				}
			}
			const rgbMatch = /^rgba?\\(\\s*([\\d.]+)\\s*[,\\s]\\s*([\\d.]+)\\s*[,\\s]\\s*([\\d.]+)/i.exec(s);
			if (rgbMatch) {
				const r = clamp01(Number(rgbMatch[1]) / 255);
				const g = clamp01(Number(rgbMatch[2]) / 255);
				const b = clamp01(Number(rgbMatch[3]) / 255);
				if (!Number.isNaN(r) && !Number.isNaN(g) && !Number.isNaN(b)) {
					return [r, g, b];
				}
			}
			return fallback;
		}

		function rgbToHsl(rgb) {
			const r = rgb[0];
			const g = rgb[1];
			const b = rgb[2];
			const max = Math.max(r, g, b);
			const min = Math.min(r, g, b);
			const l = (max + min) * 0.5;
			if (max === min) return [0, 0, l];
			const d = max - min;
			const s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
			let h = 0;
			if (max === r) {
				h = ((g - b) / d + (g < b ? 6 : 0)) / 6;
			} else if (max === g) {
				h = ((b - r) / d + 2) / 6;
			} else {
				h = ((r - g) / d + 4) / 6;
			}
			return [h, s, l];
		}

		function hueToChannel(p, q, tInput) {
			let t = tInput;
			if (t < 0) t += 1;
			if (t > 1) t -= 1;
			if (t < 1 / 6) return p + (q - p) * 6 * t;
			if (t < 0.5) return q;
			if (t < 2 / 3) return p + (q - p) * (2 / 3 - t) * 6;
			return p;
		}

		function hslToRgb(h, s, l) {
			const hue = ((h % 1) + 1) % 1;
			const sat = clamp01(s);
			const light = clamp01(l);
			if (sat === 0) return [light, light, light];
			const q = light < 0.5 ? light * (1 + sat) : light + sat - light * sat;
			const p = 2 * light - q;
			return [
				hueToChannel(p, q, hue + 1 / 3),
				hueToChannel(p, q, hue),
				hueToChannel(p, q, hue - 1 / 3),
			];
		}

		function createRng(seed) {
			let state = seed >>> 0;
			return function () {
				state = (state + 0x6d2b79f5) >>> 0;
				let t = Math.imul(state ^ (state >>> 15), 1 | state);
				t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
				return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
			};
		}

		class ThemePalette {
			constructor() {
				this.signature = '';
				this.cached = {
					bg: [0.06, 0.08, 0.11],
					deep: [0.09, 0.16, 0.32],
					accent: [0.18, 0.44, 0.90],
					comp: [0.34, 0.36, 0.92],
					crest: [0.86, 0.93, 1.0],
				};
			}

			resolve(accentStr, bgStr, isDark) {
				const sig = (isDark ? 'd|' : 'l|') + (accentStr || '') + '|' + (bgStr || '');
				if (sig === this.signature) return this.cached;
				this.signature = sig;

				const accent = parseCssColor(accentStr, isDark ? [0.18, 0.44, 0.9] : [0.11, 0.35, 0.77]);
				const bg = parseCssColor(bgStr, isDark ? [0.06, 0.08, 0.11] : [0.94, 0.96, 0.98]);
				const hsl = rgbToHsl(accent);
				const h = hsl[0];
				const s = hsl[1];
				const l = hsl[2];

				const deep = isDark
					? hslToRgb(h - 0.06, Math.min(0.68, s * 0.72 + 0.10), Math.max(0.15, l * 0.34))
					: hslToRgb(h - 0.05, Math.min(0.46, s * 0.60 + 0.06), Math.min(0.76, l + 0.24));
				const comp = isDark
					? hslToRgb(h + 0.11, Math.min(0.84, s * 0.86 + 0.12), Math.min(0.64, Math.max(0.44, l + 0.06)))
					: hslToRgb(h + 0.11, Math.min(0.68, s * 0.76 + 0.08), Math.max(0.34, Math.min(0.54, l + 0.03)));
				const crest = isDark
					? lerpRgb(hslToRgb(h + 0.02, Math.min(0.72, s * 0.65 + 0.1), 0.82), [0.94, 0.97, 1.0], 0.45)
					: lerpRgb(hslToRgb(h - 0.04, Math.min(0.82, s + 0.12), 0.24), [0.06, 0.09, 0.16], 0.26);

				this.cached = { bg, deep, accent, comp, crest };
				return this.cached;
			}

			reset() {
				this.signature = '';
			}
		}

		class SmoothPointer {
			constructor() {
				this.x = 0.5;
				this.y = 0.5;
				this.active = 0;
			}

			update(pointer, width, height, dt, enabled, posRate, activeRate) {
				const isActive = Boolean(enabled && pointer && pointer.active);
				const pRate = posRate === undefined ? 3.0 : posRate;
				const aRate = activeRate === undefined ? 2.2 : activeRate;
				const ease = Math.min(1, dt * pRate);
				if (isActive) {
					this.x += (pointer.x / Math.max(1, width) - this.x) * ease;
					this.y += (pointer.y / Math.max(1, height) - this.y) * ease;
				}
				this.active += ((isActive ? 1 : 0) - this.active) * Math.min(1, dt * aRate);
			}

			reset() {
				this.x = 0.5;
				this.y = 0.5;
				this.active = 0;
			}
		}

		class ShaderProgram {
			static compile(gl, type, source) {
				const shader = gl.createShader(type);
				if (!shader) return null;
				gl.shaderSource(shader, source);
				gl.compileShader(shader);
				if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) {
					gl.deleteShader(shader);
					return null;
				}
				return shader;
			}

			static create(gl, vsSrc, fsSrc, tfVaryings) {
				const vs = ShaderProgram.compile(gl, gl.VERTEX_SHADER, vsSrc);
				const fs = ShaderProgram.compile(gl, gl.FRAGMENT_SHADER, fsSrc);
				if (!vs || !fs) {
					if (vs) gl.deleteShader(vs);
					if (fs) gl.deleteShader(fs);
					return null;
				}

				const program = gl.createProgram();
				if (!program) {
					gl.deleteShader(vs);
					gl.deleteShader(fs);
					return null;
				}

				gl.attachShader(program, vs);
				gl.attachShader(program, fs);
				if (tfVaryings && tfVaryings.length > 0) {
					gl.transformFeedbackVaryings(program, tfVaryings, gl.INTERLEAVED_ATTRIBS);
				}
				gl.linkProgram(program);
				gl.deleteShader(vs);
				gl.deleteShader(fs);

				if (!gl.getProgramParameter(program, gl.LINK_STATUS)) {
					gl.deleteProgram(program);
					return null;
				}

				return new ShaderProgram(gl, program);
			}

			constructor(gl, program) {
				this.gl = gl;
				this.program = program;
				this.uniforms = new Map();
			}

			use() {
				this.gl.useProgram(this.program);
			}

			loc(name) {
				let location = this.uniforms.get(name);
				if (location === undefined) {
					location = this.gl.getUniformLocation(this.program, name);
					this.uniforms.set(name, location);
				}
				return location;
			}

			set1i(name, x) {
				this.gl.uniform1i(this.loc(name), x);
			}

			set1f(name, x) {
				this.gl.uniform1f(this.loc(name), x);
			}

			set2f(name, x, y) {
				this.gl.uniform2f(this.loc(name), x, y);
			}

			set3f(name, x, y, z) {
				this.gl.uniform3f(this.loc(name), x, y, z);
			}

			dispose() {
				if (!this.gl.isContextLost()) {
					this.gl.deleteProgram(this.program);
				}
				this.uniforms.clear();
			}
		}

		class FullscreenQuad {
			static create(gl) {
				const buffer = gl.createBuffer();
				const vao = gl.createVertexArray();
				if (!buffer || !vao) {
					if (buffer) gl.deleteBuffer(buffer);
					if (vao) gl.deleteVertexArray(vao);
					return null;
				}

				gl.bindVertexArray(vao);
				gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
				gl.bufferData(
					gl.ARRAY_BUFFER,
					new Float32Array([-1, -1, 1, -1, -1, 1, -1, 1, 1, -1, 1, 1]),
					gl.STATIC_DRAW
				);
				gl.enableVertexAttribArray(0);
				gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
				gl.bindVertexArray(null);
				gl.bindBuffer(gl.ARRAY_BUFFER, null);

				return new FullscreenQuad(gl, buffer, vao);
			}

			constructor(gl, buffer, vao) {
				this.gl = gl;
				this.buffer = buffer;
				this.vao = vao;
			}

			draw() {
				this.gl.bindVertexArray(this.vao);
				this.gl.drawArrays(this.gl.TRIANGLES, 0, 6);
				this.gl.bindVertexArray(null);
			}

			dispose() {
				if (!this.gl.isContextLost()) {
					this.gl.deleteBuffer(this.buffer);
					this.gl.deleteVertexArray(this.vao);
				}
			}
		}

		class CanvasAnimation {
			constructor(targetFps) {
				this.simTime = 0;
				this.targetFps = targetFps || 0;
				this.frameAccum = 0;
				this.hasRenderedFrame = false;
			}

			consumeFrameStep(dt, forceDraw) {
				if (this.targetFps <= 0 || dt <= 0) {
					return dt;
				}
				const interval = 1 / this.targetFps;
				this.frameAccum += dt;
				if (!forceDraw && this.hasRenderedFrame && this.frameAccum < interval * 0.78) {
					return null;
				}
				const consumed = Math.min(0.1, this.frameAccum);
				this.frameAccum = 0;
				return consumed;
			}

			setup(api) {
				this.simTime = api.time;
				this.frameAccum = 0;
				this.hasRenderedFrame = false;
			}

			resize() {
				this.hasRenderedFrame = false;
			}

			onParamsChange() {
				this.hasRenderedFrame = false;
			}

			render() {}

			saveState() {
				return undefined;
			}

			cleanup() {
				this.simTime = 0;
				this.frameAccum = 0;
				this.hasRenderedFrame = false;
			}
		}

		const DEFAULT_QUAD_VS = '#version 300 es\\nlayout(location = 0) in vec2 aPos;\\nvoid main() {\\n  gl_Position = vec4(aPos, 0.0, 1.0);\\n}\\n';

		class WebGL2ShaderAnimation extends CanvasAnimation {
			constructor(options) {
				super(options && options.targetFps ? options.targetFps : 0);
				this.vertexShader = (options && options.vertexShader) || DEFAULT_QUAD_VS;
				this.fragmentShader = options.fragmentShader;
				this.maxGlWidth = (options && options.maxGlWidth) || 1920;
				this.maxGlHeight = (options && options.maxGlHeight) || 1200;
				this.glCanvas = null;
				this.gl = null;
				this.ownsGlContext = false;
				this.program = null;
				this.quad = null;
				this.glW = 0;
				this.glH = 0;
				this.glFailed = false;
				this.glRetries = 0;
				this.glRetryAfter = 0;
			}

			computeGlSize(width, height, dpr, resolutionScale) {
				const safeDpr = Math.min(2, Math.max(1, dpr || 1));
				const safeScale = Math.min(1, Math.max(0.25, resolutionScale || 1));
				const physW = Math.max(1, width * safeDpr * safeScale);
				const physH = Math.max(1, height * safeDpr * safeScale);
				const scaleCap = Math.min(1, this.maxGlWidth / physW, this.maxGlHeight / physH);
				return [
					Math.max(64, Math.round(physW * scaleCap)),
					Math.max(64, Math.round(physH * scaleCap)),
				];
			}

			ensureWebGl(hostCanvas, hostGl, width, height, dpr, resolutionScale) {
				if (this.glFailed) return false;
				if (!hostGl && typeof OffscreenCanvas !== 'function') return false;

				const size = this.computeGlSize(width, height, dpr, resolutionScale);
				const targetW = size[0];
				const targetH = size[1];

				if (this.gl && this.glCanvas && this.program && this.quad) {
					if (this.gl.isContextLost()) {
						this.releaseWebGl(false);
						this.glRetries++;
						if (this.glRetries > 4) {
							this.glFailed = true;
						} else {
							this.glRetryAfter = performance.now() + 500 * this.glRetries;
						}
						return false;
					}
					if (targetW !== this.glW || targetH !== this.glH) {
						this.glW = targetW;
						this.glH = targetH;
						this.glCanvas.width = targetW;
						this.glCanvas.height = targetH;
						this.gl.viewport(0, 0, targetW, targetH);
					}
					return true;
				}

				if (this.glRetryAfter > 0 && performance.now() < this.glRetryAfter) return false;

				let context = null;
				let ownsContext = false;
				try {
					this.glW = targetW;
					this.glH = targetH;
					if (hostGl && !hostGl.isContextLost()) {
						this.glCanvas = hostCanvas;
						this.glCanvas.width = targetW;
						this.glCanvas.height = targetH;
						context = hostGl;
						ownsContext = false;
					} else {
						this.glCanvas = new OffscreenCanvas(targetW, targetH);
						context = this.glCanvas.getContext('webgl2', {
							alpha: true,
							antialias: false,
							depth: false,
							stencil: false,
							premultipliedAlpha: true,
							preserveDrawingBuffer: false,
							powerPreference: 'default',
						});
						ownsContext = true;
					}
					this.ownsGlContext = ownsContext;
					if (!context || context.isContextLost()) {
						this.glFailed = true;
						this.glCanvas = null;
						return false;
					}

					const program = ShaderProgram.create(context, this.vertexShader, this.fragmentShader);
					const quad = program ? FullscreenQuad.create(context) : null;
					if (!program || !quad) {
						if (program) program.dispose();
						if (quad) quad.dispose();
						if (ownsContext) {
							const ext = context.getExtension('WEBGL_lose_context');
							if (ext) ext.loseContext();
						}
						this.glFailed = true;
						this.glCanvas = null;
						return false;
					}

					this.gl = context;
					this.program = program;
					this.quad = quad;
					this.gl.viewport(0, 0, targetW, targetH);
					this.glRetries = 0;
					this.glRetryAfter = 0;
					return true;
				} catch {
					if (ownsContext && context) {
						const ext = context.getExtension('WEBGL_lose_context');
						if (ext) ext.loseContext();
					}
					this.releaseWebGl(false);
					this.glFailed = true;
					return false;
				}
			}

			presentWebGl(frame) {
				if (this.ownsGlContext && frame.ctx && this.glCanvas) {
					frame.ctx.clearRect(0, 0, frame.width, frame.height);
					frame.ctx.imageSmoothingEnabled = true;
					frame.ctx.drawImage(this.glCanvas, 0, 0, frame.width, frame.height);
				}
			}

			releaseWebGl(loseContext) {
				if (this.program) this.program.dispose();
				if (this.quad) this.quad.dispose();
				if (loseContext && this.ownsGlContext && this.gl && !this.gl.isContextLost()) {
					const ext = this.gl.getExtension('WEBGL_lose_context');
					if (ext) ext.loseContext();
				}
				this.gl = null;
				this.glCanvas = null;
				this.ownsGlContext = false;
				this.program = null;
				this.quad = null;
				this.glW = 0;
				this.glH = 0;
			}

			cleanup() {
				super.cleanup();
				this.releaseWebGl(true);
				this.glFailed = false;
				this.glRetries = 0;
				this.glRetryAfter = 0;
			}
		}

		const GPUUsage = {
			MAP_READ: 0x0001,
			MAP_WRITE: 0x0002,
			COPY_SRC: 0x0004,
			COPY_DST: 0x0008,
			INDEX: 0x0010,
			VERTEX: 0x0020,
			UNIFORM: 0x0040,
			STORAGE: 0x0080,
			INDIRECT: 0x0100,
			TEX_COPY_SRC: 0x0001,
			TEX_COPY_DST: 0x0002,
			TEX_BINDING: 0x0004,
			TEX_STORAGE: 0x0008,
			TEX_RENDER_ATTACHMENT: 0x0010,
		};

		const GPUBlend = {
			premultiplied: {
				color: { srcFactor: 'one', dstFactor: 'one-minus-src-alpha', operation: 'add' },
				alpha: { srcFactor: 'one', dstFactor: 'one-minus-src-alpha', operation: 'add' },
			},
			additive: {
				color: { srcFactor: 'one', dstFactor: 'one', operation: 'add' },
				alpha: { srcFactor: 'one', dstFactor: 'one-minus-src-alpha', operation: 'add' },
			},
		};

		const DEFAULT_WGSL_FULLSCREEN_VS =
			'@vertex fn vs_main(@builtin(vertex_index) idx: u32) -> @builtin(position) vec4<f32> {\\n' +
			'  var pos = array<vec2<f32>, 3>(vec2<f32>(-1.0, -1.0), vec2<f32>(3.0, -1.0), vec2<f32>(-1.0, 3.0));\\n' +
			'  return vec4<f32>(pos[idx], 0.0, 1.0);\\n' +
			'}\\n';

		class WebGPUAnimation extends CanvasAnimation {
			constructor(options) {
				super(options && options.targetFps ? options.targetFps : 0);
				this.maxGpuWidth = (options && options.maxGpuWidth) || 2560;
				this.maxGpuHeight = (options && options.maxGpuHeight) || 1600;
				this.minGpuSize = (options && options.minGpuSize) || 64;
				this.resizeDebounceMs = options && typeof options.resizeDebounceMs === 'number'
					? options.resizeDebounceMs
					: 120;
				this.gpuCanvas = null;
				this.gpuDevice = null;
				this.gpuContext = null;
				this.gpuFormat = 'bgra8unorm';
				this.gpuW = 0;
				this.gpuH = 0;
				this.pendingGpuW = 0;
				this.pendingGpuH = 0;
				this.pendingResizeAt = 0;
				this.gpuFailed = false;
			}

			computeGpuSize(width, height, dpr, resolutionScale) {
				const safeDpr = Math.min(2, Math.max(1, dpr || 1));
				const safeScale = Math.min(1, Math.max(0.25, resolutionScale || 1));
				const physW = Math.max(1, width * safeDpr * safeScale);
				const physH = Math.max(1, height * safeDpr * safeScale);
				const scaleCap = Math.min(1, this.maxGpuWidth / physW, this.maxGpuHeight / physH);
				return [
					Math.max(this.minGpuSize, Math.round(physW * scaleCap)),
					Math.max(this.minGpuSize, Math.round(physH * scaleCap)),
				];
			}

			onGpuInit(_width, _height) {}

			onGpuResize(_oldW, _oldH, _newW, _newH) {}

			onGpuRelease() {}

			createUniformBuffer(sizeOrData) {
				const isView = ArrayBuffer.isView(sizeOrData);
				const size = isView ? sizeOrData.byteLength : Math.max(16, Number(sizeOrData) || 16);
				const buf = this.gpuDevice.createBuffer({
					size,
					usage: GPUUsage.UNIFORM | GPUUsage.COPY_DST,
				});
				if (isView) {
					this.gpuDevice.queue.writeBuffer(buf, 0, sizeOrData);
				}
				return buf;
			}

			createStorageBuffer(sizeOrData, extraUsage) {
				const isView = ArrayBuffer.isView(sizeOrData);
				const size = isView ? sizeOrData.byteLength : Math.max(4, Number(sizeOrData) || 4);
				const buf = this.gpuDevice.createBuffer({
					size,
					usage: GPUUsage.STORAGE | GPUUsage.COPY_DST | (extraUsage || 0),
				});
				if (isView) {
					this.gpuDevice.queue.writeBuffer(buf, 0, sizeOrData);
				}
				return buf;
			}

			createComputePipeline(code, entryPoint) {
				const module = this.gpuDevice.createShaderModule({ code });
				return this.gpuDevice.createComputePipeline({
					layout: 'auto',
					compute: {
						module,
						entryPoint: entryPoint || 'main',
					},
				});
			}

			createRenderPipeline(options) {
				const vertexEntry = (options && options.vertexEntryPoint) || 'vs_main';
				const fragmentEntry = (options && options.fragmentEntryPoint) || 'fs_main';
				const rawCode = options.code;
				const hasVertexFn = new RegExp('\\\\bfn\\\\s+' + vertexEntry + '\\\\b').test(rawCode);
				const fullCode = hasVertexFn || vertexEntry !== 'vs_main'
					? rawCode
					: DEFAULT_WGSL_FULLSCREEN_VS + '\\n' + rawCode;
				const module = this.gpuDevice.createShaderModule({ code: fullCode });
				const target = { format: this.gpuFormat };
				if (options && options.blend) {
					target.blend = options.blend;
				}
				return this.gpuDevice.createRenderPipeline({
					layout: 'auto',
					vertex: {
						module,
						entryPoint: vertexEntry,
					},
					fragment: {
						module,
						entryPoint: fragmentEntry,
						targets: [target],
					},
					primitive: {
						topology: (options && options.topology) || 'triangle-list',
					},
				});
			}

			createBindGroup(pipeline, resources, groupIndex) {
				const entries = [];
				for (let i = 0; i < resources.length; i++) {
					const r = resources[i];
					const isBuffer = Boolean(
						r && typeof r === 'object' && typeof r.destroy === 'function' && typeof r.createView !== 'function',
					);
					entries.push({
						binding: i,
						resource: isBuffer ? { buffer: r } : r,
					});
				}
				return this.gpuDevice.createBindGroup({
					layout: pipeline.getBindGroupLayout(groupIndex || 0),
					entries,
				});
			}

			ensureWebGpu(hostCanvas, hostGpu, width, height, dpr, resolutionScale) {
				if (this.gpuFailed) return false;
				if (!hostCanvas || !hostGpu || !hostGpu.device || !hostGpu.context) return false;

				const size = this.computeGpuSize(width, height, dpr, resolutionScale);
				const targetW = size[0];
				const targetH = size[1];

				if (this.gpuDevice === hostGpu.device && this.gpuContext === hostGpu.context) {
					if (targetW !== this.gpuW || targetH !== this.gpuH) {
						const now = performance.now();
						if (targetW !== this.pendingGpuW || targetH !== this.pendingGpuH) {
							this.pendingGpuW = targetW;
							this.pendingGpuH = targetH;
							this.pendingResizeAt = now;
						} else if (now - this.pendingResizeAt >= this.resizeDebounceMs) {
							const oldW = this.gpuW;
							const oldH = this.gpuH;
							this.gpuW = targetW;
							this.gpuH = targetH;
							this.pendingGpuW = 0;
							this.pendingGpuH = 0;
							this.gpuCanvas.width = targetW;
							this.gpuCanvas.height = targetH;
							try {
								this.gpuContext.configure({
									device: this.gpuDevice,
									format: this.gpuFormat,
									alphaMode: 'premultiplied',
								});
								this.onGpuResize(oldW, oldH, targetW, targetH);
							} catch {
								return false;
							}
						}
					} else {
						this.pendingGpuW = 0;
						this.pendingGpuH = 0;
					}
					return true;
				}

				if (this.gpuDevice && this.gpuDevice !== hostGpu.device) {
					this.releaseWebGpu();
				}

				try {
					this.gpuCanvas = hostCanvas;
					this.gpuDevice = hostGpu.device;
					this.gpuContext = hostGpu.context;
					this.gpuFormat = hostGpu.format || 'bgra8unorm';
					this.gpuW = targetW;
					this.gpuH = targetH;
					this.pendingGpuW = 0;
					this.pendingGpuH = 0;
					this.pendingResizeAt = 0;
					if (this.gpuCanvas.width !== targetW || this.gpuCanvas.height !== targetH) {
						this.gpuCanvas.width = targetW;
						this.gpuCanvas.height = targetH;
					}
					this.gpuContext.configure({
						device: this.gpuDevice,
						format: this.gpuFormat,
						alphaMode: 'premultiplied',
					});
					this.onGpuInit(targetW, targetH);
					return true;
				} catch {
					this.releaseWebGpu();
					this.gpuFailed = true;
					return false;
				}
			}

			beginRenderPass(encoder, clearColor) {
				if (!this.gpuContext || !encoder) return null;
				let view = null;
				try {
					const texture = this.gpuContext.getCurrentTexture();
					if (!texture) return null;
					view = texture.createView();
				} catch {
					return null;
				}
				const cc = clearColor || [0, 0, 0, 0];
				return encoder.beginRenderPass({
					colorAttachments: [
						{
							view,
							loadOp: 'clear',
							storeOp: 'store',
							clearValue: { r: cc[0], g: cc[1], b: cc[2], a: cc[3] },
						},
					],
				});
			}

			releaseWebGpu() {
				try {
					this.onGpuRelease();
				} catch {
					// Ignore user release errors during teardown.
				}
				this.gpuCanvas = null;
				this.gpuDevice = null;
				this.gpuContext = null;
				this.gpuW = 0;
				this.gpuH = 0;
				this.pendingGpuW = 0;
				this.pendingGpuH = 0;
				this.pendingResizeAt = 0;
			}

			cleanup() {
				super.cleanup();
				this.releaseWebGpu();
				this.gpuFailed = false;
			}
		}

		class WebGPUShaderAnimation extends WebGPUAnimation {
			constructor(options) {
				super({
					maxGpuWidth: (options && options.maxGpuWidth) || 1920,
					maxGpuHeight: (options && options.maxGpuHeight) || 1200,
					targetFps: options && options.targetFps ? options.targetFps : 0,
				});
				this.shaderCode = options.shaderCode;
				this.vertexEntryPoint = (options && options.vertexEntryPoint) || 'vs_main';
				this.fragmentEntryPoint = (options && options.fragmentEntryPoint) || 'fs_main';
				this.gpuPipeline = null;
			}

			onGpuInit() {
				this.gpuPipeline = this.createRenderPipeline({
					code: this.shaderCode,
					vertexEntryPoint: this.vertexEntryPoint,
					fragmentEntryPoint: this.fragmentEntryPoint,
				});
			}

			onGpuRelease() {
				this.gpuPipeline = null;
			}
		}

		return {
			clamp01,
			lerp,
			lerpRgb,
			parseCssColor,
			rgbToHsl,
			hslToRgb,
			createRng,
			ThemePalette,
			SmoothPointer,
			ShaderProgram,
			FullscreenQuad,
			CanvasAnimation,
			WebGL2ShaderAnimation,
			GPUUsage,
			GPUBlend,
			WebGPUAnimation,
			WebGPUShaderAnimation,
		};
	})();
`;
