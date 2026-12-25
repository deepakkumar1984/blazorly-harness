import { baseRadiusForKind, edgeStyle, kindStyle } from './graph-colors';

export interface CanvasGraphNode {
  id: string;
  label: string;
  fullLabel: string;
  kind: string;
  symbolCount?: number;
  inCalls?: number;
  outCalls?: number;
  inWeight?: number;
  outWeight?: number;
  file?: string;
  line?: number;
  project?: string;
  isSeed?: boolean;
  partial?: boolean;
}

export interface CanvasGraphEdge {
  src: string;
  dst: string;
  kind: string;
  weight?: number;
}

export interface PositionedCanvasNode extends CanvasGraphNode {
  x: number;
  y: number;
}

export interface GraphCanvasCallbacks {
  onSelect: (id: string | null) => void;
  onDoubleClick: (id: string) => void;
  onNodeMove: (id: string, x: number, y: number) => void;
  onHover: (id: string | null, clientX: number, clientY: number) => void;
}

const NODE_VS = `#version 300 es
layout(location = 0) in vec3 a_posRad;
layout(location = 1) in vec4 a_color;
layout(location = 2) in float a_selected;

uniform vec2 u_viewport;
uniform vec2 u_offset;
uniform float u_scale;

out vec2 v_localPx;
flat out float v_radiusPx;
flat out vec4 v_color;
flat out float v_selected;

void main() {
    vec2 corner = vec2(
        (gl_VertexID == 1 || gl_VertexID == 4 || gl_VertexID == 5) ? 1.0 : -1.0,
        (gl_VertexID == 2 || gl_VertexID == 3 || gl_VertexID == 5) ? 1.0 : -1.0
    );
    float r = clamp(a_posRad.z * pow(u_scale, 0.45), 3.5, 40.0);
    float extent = r + 5.0;
    vec2 centerPx = a_posRad.xy * u_scale + u_offset;
    vec2 posPx = centerPx + corner * extent;
    v_localPx = corner * extent;
    v_radiusPx = r;
    v_color = a_color;
    v_selected = a_selected;
    gl_Position = vec4((posPx / u_viewport * 2.0 - 1.0) * vec2(1.0, -1.0), 0.0, 1.0);
}`;

const NODE_FS = `#version 300 es
precision highp float;
in vec2 v_localPx;
flat in float v_radiusPx;
flat in vec4 v_color;
flat in float v_selected;
uniform float u_dark;
out vec4 outColor;

void main() {
    float d = length(v_localPx);
    float fillAlpha = 1.0 - smoothstep(v_radiusPx - 0.7, v_radiusPx + 0.7, d);
    if (fillAlpha <= 0.002) discard;

    float borderWidth = mix(1.6, 3.2, v_selected);
    float borderAlpha = (1.0 - smoothstep(borderWidth - 0.6, borderWidth + 0.6, abs(d - (v_radiusPx - borderWidth * 0.5))));
    vec3 normalBorder = mix(v_color.rgb * 0.62, v_color.rgb * 1.3, u_dark);
    vec3 selectBorder = mix(vec3(0.12, 0.32, 0.92), vec3(0.4, 0.7, 1.0), u_dark);
    vec3 bCol = v_selected > 0.5 ? selectBorder : normalBorder;
    vec3 col = mix(v_color.rgb, bCol, clamp(borderAlpha, 0.0, 1.0));

    outColor = vec4(col, v_color.a * fillAlpha);
}`;

const EDGE_VS = `#version 300 es
layout(location = 0) in vec2 a_p1;
layout(location = 1) in vec2 a_p2;
layout(location = 2) in vec4 a_color;
layout(location = 3) in vec2 a_meta;

uniform vec2 u_viewport;
uniform vec2 u_offset;
uniform float u_scale;

out vec2 v_fragPx;
flat out vec2 v_p1Px;
flat out vec2 v_p2Px;
flat out vec4 v_color;
flat out float v_halfW;
flat out float v_dashed;

void main() {
    vec2 corner = vec2(
        (gl_VertexID == 1 || gl_VertexID == 4 || gl_VertexID == 5) ? 1.0 : -1.0,
        (gl_VertexID == 2 || gl_VertexID == 3 || gl_VertexID == 5) ? 1.0 : -1.0
    );
    vec2 p1 = a_p1 * u_scale + u_offset;
    vec2 p2 = a_p2 * u_scale + u_offset;
    vec2 delta = p2 - p1;
    float len = length(delta);
    vec2 dir = len > 0.001 ? delta / len : vec2(1.0, 0.0);
    vec2 n = vec2(-dir.y, dir.x);
    float halfW = a_meta.x * 0.5;
    vec2 posPx = mix(p1, p2, corner.x * 0.5 + 0.5) + dir * corner.x * halfW + n * corner.y * (halfW + 0.8);
    v_fragPx = posPx;
    v_p1Px = p1;
    v_p2Px = p2;
    v_color = a_color;
    v_halfW = halfW;
    v_dashed = a_meta.y;
    gl_Position = vec4((posPx / u_viewport * 2.0 - 1.0) * vec2(1.0, -1.0), 0.0, 1.0);
}`;

const EDGE_FS = `#version 300 es
precision highp float;
in vec2 v_fragPx;
flat in vec2 v_p1Px;
flat in vec2 v_p2Px;
flat in vec4 v_color;
flat in float v_halfW;
flat in float v_dashed;
out vec4 outColor;

void main() {
    vec2 pa = v_fragPx - v_p1Px;
    vec2 ba = v_p2Px - v_p1Px;
    float len = length(ba);
    float h = len > 0.0001 ? clamp(dot(pa, ba) / dot(ba, ba), 0.0, 1.0) : 0.0;
    float d = length(pa - ba * h);
    if (v_dashed > 0.5 && mod(h * len, 9.0) > 5.0) discard;
    float a = (1.0 - smoothstep(v_halfW - 0.5, v_halfW + 0.6, d)) * v_color.a;
    if (a < 0.01) discard;
    outColor = vec4(v_color.rgb, a);
}`;

const ARROW_VS = `#version 300 es
layout(location = 0) in vec2 a_p1;
layout(location = 1) in vec2 a_p2;
layout(location = 2) in float a_dstRadius;
layout(location = 3) in vec4 a_color;

uniform vec2 u_viewport;
uniform vec2 u_offset;
uniform float u_scale;

flat out vec4 v_color;

void main() {
    if (u_scale < 0.4) {
        gl_Position = vec4(4.0, 4.0, 0.0, 1.0);
        v_color = vec4(0.0);
        return;
    }
    vec2 p1 = a_p1 * u_scale + u_offset;
    vec2 p2 = a_p2 * u_scale + u_offset;
    vec2 delta = p2 - p1;
    float len = length(delta);
    vec2 dir = len > 0.001 ? delta / len : vec2(1.0, 0.0);
    vec2 n = vec2(-dir.y, dir.x);
    float r = clamp(a_dstRadius * pow(u_scale, 0.45), 3.5, 40.0);
    float sz = clamp(6.5 * pow(u_scale, 0.25), 4.5, 11.0);
    vec2 tip = p2 - dir * (r + 2.5);
    vec2 base = tip - dir * sz;
    vec2 posPx = gl_VertexID == 0 ? tip : (gl_VertexID == 1 ? base + n * (sz * 0.48) : base - n * (sz * 0.48));
    v_color = a_color;
    gl_Position = vec4((posPx / u_viewport * 2.0 - 1.0) * vec2(1.0, -1.0), 0.0, 1.0);
}`;

const ARROW_FS = `#version 300 es
precision highp float;
flat in vec4 v_color;
out vec4 outColor;
void main() {
    outColor = v_color;
}`;

interface InternalNode extends PositionedCanvasNode {
  radiusBase: number;
}

function compileProgram(gl: WebGL2RenderingContext, vsSrc: string, fsSrc: string): WebGLProgram {
  const compile = (type: number, src: string) => {
    const sh = gl.createShader(type)!;
    gl.shaderSource(sh, src);
    gl.compileShader(sh);
    if (!gl.getShaderParameter(sh, gl.COMPILE_STATUS)) {
      const log = gl.getShaderInfoLog(sh);
      gl.deleteShader(sh);
      throw new Error(`WebGL shader compile failed: ${log}`);
    }
    return sh;
  };
  const vs = compile(gl.VERTEX_SHADER, vsSrc);
  const fs = compile(gl.FRAGMENT_SHADER, fsSrc);
  const prog = gl.createProgram()!;
  gl.attachShader(prog, vs);
  gl.attachShader(prog, fs);
  gl.linkProgram(prog);
  gl.deleteShader(vs);
  gl.deleteShader(fs);
  if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) {
    throw new Error(`WebGL program link failed: ${gl.getProgramInfoLog(prog)}`);
  }
  return prog;
}

export class GraphCanvasEngine {
  readonly supported: boolean;
  private gl: WebGL2RenderingContext | null = null;
  private nodeProg!: WebGLProgram;
  private edgeProg!: WebGLProgram;
  private arrowProg!: WebGLProgram;
  private nodeVao!: WebGLVertexArrayObject;
  private edgeVao!: WebGLVertexArrayObject;
  private arrowVao!: WebGLVertexArrayObject;
  private nodeVbo!: WebGLBuffer;
  private edgeVbo!: WebGLBuffer;
  private arrowVbo!: WebGLBuffer;

  private nodes: InternalNode[] = [];
  private nodeMap = new Map<string, InternalNode>();
  private edges: CanvasGraphEdge[] = [];
  private edgeCount = 0;
  private arrowCount = 0;
  private spatial = new Map<number, InternalNode[]>();
  private labelPool: HTMLDivElement[] = [];

  private scale = 1;
  private offsetX = 0;
  private offsetY = 0;
  private selectedId: string | null = null;
  private hoverId: string | null = null;
  private dark: boolean;
  private needsRender = true;
  private rafId = 0;
  private disposed = false;
  private cssWidth = 800;
  private cssHeight = 600;

  private dragMode: 'none' | 'pan' | 'node' = 'none';
  private dragNode: InternalNode | null = null;
  private dragStartX = 0;
  private dragStartY = 0;
  private nodeStartX = 0;
  private nodeStartY = 0;
  private pointerMoved = false;

  private resizeObserver: ResizeObserver | null = null;

  constructor(
    private canvas: HTMLCanvasElement,
    private labelLayer: HTMLDivElement,
    private minimap: HTMLCanvasElement,
    private callbacks: GraphCanvasCallbacks,
    dark: boolean,
  ) {
    this.dark = dark;
    const gl = canvas.getContext('webgl2', { antialias: true, alpha: true, premultipliedAlpha: false });
    if (!gl) {
      this.supported = false;
      return;
    }
    this.supported = true;
    this.gl = gl;

    this.nodeProg = compileProgram(gl, NODE_VS, NODE_FS);
    this.edgeProg = compileProgram(gl, EDGE_VS, EDGE_FS);
    this.arrowProg = compileProgram(gl, ARROW_VS, ARROW_FS);

    this.setupVaos(gl);

    gl.enable(gl.BLEND);
    gl.blendFunc(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA);
    gl.disable(gl.DEPTH_TEST);

    this.applyLabelTheme();

    canvas.addEventListener('pointerdown', this.handlePointerDown);
    canvas.addEventListener('pointermove', this.handlePointerMove);
    canvas.addEventListener('pointerup', this.handlePointerUp);
    canvas.addEventListener('pointercancel', this.handlePointerUp);
    canvas.addEventListener('pointerleave', this.handlePointerLeave);
    canvas.addEventListener('dblclick', this.handleDoubleClick);
    canvas.addEventListener('wheel', this.handleWheel, { passive: false });

    this.resizeObserver = new ResizeObserver(() => {
      this.updateSize();
      this.needsRender = true;
    });
    this.resizeObserver.observe(canvas);
    this.updateSize();

    this.rafId = requestAnimationFrame(this.tick);
  }

  private setupVaos(gl: WebGL2RenderingContext) {
    this.nodeVao = gl.createVertexArray()!;
    this.nodeVbo = gl.createBuffer()!;
    gl.bindVertexArray(this.nodeVao);
    gl.bindBuffer(gl.ARRAY_BUFFER, this.nodeVbo);
    const nodeStride = 8 * 4;
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 3, gl.FLOAT, false, nodeStride, 0);
    gl.vertexAttribDivisor(0, 1);
    gl.enableVertexAttribArray(1);
    gl.vertexAttribPointer(1, 4, gl.FLOAT, false, nodeStride, 12);
    gl.vertexAttribDivisor(1, 1);
    gl.enableVertexAttribArray(2);
    gl.vertexAttribPointer(2, 1, gl.FLOAT, false, nodeStride, 28);
    gl.vertexAttribDivisor(2, 1);

    this.edgeVao = gl.createVertexArray()!;
    this.edgeVbo = gl.createBuffer()!;
    gl.bindVertexArray(this.edgeVao);
    gl.bindBuffer(gl.ARRAY_BUFFER, this.edgeVbo);
    const edgeStride = 10 * 4;
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 2, gl.FLOAT, false, edgeStride, 0);
    gl.vertexAttribDivisor(0, 1);
    gl.enableVertexAttribArray(1);
    gl.vertexAttribPointer(1, 2, gl.FLOAT, false, edgeStride, 8);
    gl.vertexAttribDivisor(1, 1);
    gl.enableVertexAttribArray(2);
    gl.vertexAttribPointer(2, 4, gl.FLOAT, false, edgeStride, 16);
    gl.vertexAttribDivisor(2, 1);
    gl.enableVertexAttribArray(3);
    gl.vertexAttribPointer(3, 2, gl.FLOAT, false, edgeStride, 32);
    gl.vertexAttribDivisor(3, 1);

    this.arrowVao = gl.createVertexArray()!;
    this.arrowVbo = gl.createBuffer()!;
    gl.bindVertexArray(this.arrowVao);
    gl.bindBuffer(gl.ARRAY_BUFFER, this.arrowVbo);
    const arrowStride = 9 * 4;
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 2, gl.FLOAT, false, arrowStride, 0);
    gl.vertexAttribDivisor(0, 1);
    gl.enableVertexAttribArray(1);
    gl.vertexAttribPointer(1, 2, gl.FLOAT, false, arrowStride, 8);
    gl.vertexAttribDivisor(1, 1);
    gl.enableVertexAttribArray(2);
    gl.vertexAttribPointer(2, 1, gl.FLOAT, false, arrowStride, 16);
    gl.vertexAttribDivisor(2, 1);
    gl.enableVertexAttribArray(3);
    gl.vertexAttribPointer(3, 4, gl.FLOAT, false, arrowStride, 20);
    gl.vertexAttribDivisor(3, 1);

    gl.bindVertexArray(null);
  }

  setTheme(dark: boolean) {
    if (this.dark === dark) return;
    this.dark = dark;
    this.applyLabelTheme();
    this.rebuildGpuBuffers();
    this.needsRender = true;
  }

  private applyLabelTheme() {
    const bg = this.dark ? 'rgba(18, 20, 26, 0.88)' : 'rgba(255, 255, 255, 0.92)';
    const color = this.dark ? '#e5e7eb' : '#262626';
    const border = this.dark ? 'rgba(255,255,255,0.12)' : 'rgba(0,0,0,0.10)';
    for (const div of this.labelPool) {
      div.style.background = bg;
      div.style.color = color;
      div.style.borderColor = border;
    }
  }

  setData(nodes: PositionedCanvasNode[], edges: CanvasGraphEdge[]) {
    this.nodes = nodes.map((n) => ({
      ...n,
      radiusBase: baseRadiusForKind(n.kind, n.symbolCount),
    }));
    this.nodeMap = new Map(this.nodes.map((n) => [n.id, n]));
    this.edges = edges.filter((e) => this.nodeMap.has(e.src) && this.nodeMap.has(e.dst) && e.src !== e.dst);
    this.rebuildSpatialIndex();
    this.rebuildGpuBuffers();
    this.needsRender = true;
  }

  setPositions(positions: Map<string, { x: number; y: number }>) {
    for (const n of this.nodes) {
      const p = positions.get(n.id);
      if (p) {
        n.x = p.x;
        n.y = p.y;
      }
    }
    this.rebuildSpatialIndex();
    this.rebuildGpuBuffers();
    this.needsRender = true;
  }

  setSelected(selectedId: string | null) {
    if (this.selectedId === selectedId) return;
    this.selectedId = selectedId;
    this.rebuildGpuBuffers();
    this.needsRender = true;
  }

  getPositionsSnapshot(): Map<string, { x: number; y: number }> {
    return new Map(this.nodes.map((n) => [n.id, { x: n.x, y: n.y }]));
  }

  private nodeScreenRadius(n: InternalNode): number {
    return Math.max(3.5, Math.min(40, n.radiusBase * Math.pow(this.scale, 0.45)));
  }

  private rebuildSpatialIndex() {
    this.spatial.clear();
    for (const n of this.nodes) {
      const gx = Math.floor(n.x / 128);
      const gy = Math.floor(n.y / 128);
      const key = ((gx * 73856093) ^ (gy * 19349663)) | 0;
      const list = this.spatial.get(key);
      if (list) list.push(n);
      else this.spatial.set(key, [n]);
    }
  }

  private hitTest(clientX: number, clientY: number): InternalNode | null {
    const rect = this.canvas.getBoundingClientRect();
    const sx = clientX - rect.left;
    const sy = clientY - rect.top;
    const wx = (sx - this.offsetX) / this.scale;
    const wy = (sy - this.offsetY) / this.scale;
    const gx = Math.floor(wx / 128);
    const gy = Math.floor(wy / 128);

    let best: InternalNode | null = null;
    let bestDist = Infinity;
    for (let dx = -1; dx <= 1; dx++) {
      for (let dy = -1; dy <= 1; dy++) {
        const key = (((gx + dx) * 73856093) ^ ((gy + dy) * 19349663)) | 0;
        const list = this.spatial.get(key);
        if (!list) continue;
        for (const n of list) {
          const rWorld = (this.nodeScreenRadius(n) + 4) / this.scale;
          const d = Math.hypot(n.x - wx, n.y - wy);
          if (d <= rWorld && d < bestDist) {
            best = n;
            bestDist = d;
          }
        }
      }
    }
    return best;
  }

  private rebuildGpuBuffers() {
    const gl = this.gl;
    if (!gl) return;

    const activeId = this.hoverId ?? this.selectedId;
    const connected = new Set<string>();
    if (activeId) {
      connected.add(activeId);
      for (const e of this.edges) {
        if (e.src === activeId) connected.add(e.dst);
        if (e.dst === activeId) connected.add(e.src);
      }
    }

    const nodeBuf = new Float32Array(this.nodes.length * 8);
    this.nodes.forEach((n, i) => {
      const ks = kindStyle(n.kind);
      const o = i * 8;
      nodeBuf[o] = n.x;
      nodeBuf[o + 1] = n.y;
      nodeBuf[o + 2] = n.radiusBase;
      nodeBuf[o + 3] = ks.rgb[0];
      nodeBuf[o + 4] = ks.rgb[1];
      nodeBuf[o + 5] = ks.rgb[2];
      const dim = activeId && !connected.has(n.id) ? 1 : 0;
      nodeBuf[o + 6] = dim ? 0.28 : 1;
      nodeBuf[o + 7] = n.id === this.selectedId ? 1 : n.id === this.hoverId ? 0.6 : 0;
    });

    gl.bindBuffer(gl.ARRAY_BUFFER, this.nodeVbo);
    gl.bufferData(gl.ARRAY_BUFFER, nodeBuf, gl.DYNAMIC_DRAW);

    const drawable = this.edges.filter((e) => e.src !== e.dst);
    const edgeBuf = new Float32Array(drawable.length * 10);
    const arrowBuf = new Float32Array(drawable.length * 9);
    let ec = 0;
    let ac = 0;
    const baseEdgeRgb = this.dark ? [0.58, 0.64, 0.72] : [0.45, 0.5, 0.56];
    const archRgb = edgeStyle('Architecture').rgb;

    for (const e of drawable) {
      const s = this.nodeMap.get(e.src)!;
      const d = this.nodeMap.get(e.dst)!;
      const incident = activeId ? e.src === activeId || e.dst === activeId : false;

      let r = baseEdgeRgb[0];
      let g = baseEdgeRgb[1];
      let b = baseEdgeRgb[2];
      let alpha = this.dark ? 0.26 : 0.3;
      let width = 1.2;
      let dashed = 0;

      if (e.kind === 'Architecture') {
        r = archRgb[0];
        g = archRgb[1];
        b = archRgb[2];
        const w = Math.max(1, e.weight ?? 1);
        width = Math.min(6, 1.2 + Math.log2(w) * 0.7);
        alpha = activeId ? (incident ? 0.85 : 0.07) : 0.45;
      } else if (e.kind === 'Member') {
        width = 1;
        dashed = 1;
        alpha = activeId ? (incident ? 0.65 : 0.07) : 0.36;
      } else {
        const es = edgeStyle(e.kind);
        r = es.rgb[0];
        g = es.rgb[1];
        b = es.rgb[2];
        if (activeId) {
          alpha = incident ? 0.9 : 0.05;
          width = incident ? 2.2 : 1.1;
        } else {
          alpha = this.dark ? 0.36 : 0.4;
          width = 1.3;
        }
      }

      const eo = ec * 10;
      edgeBuf[eo] = s.x;
      edgeBuf[eo + 1] = s.y;
      edgeBuf[eo + 2] = d.x;
      edgeBuf[eo + 3] = d.y;
      edgeBuf[eo + 4] = r;
      edgeBuf[eo + 5] = g;
      edgeBuf[eo + 6] = b;
      edgeBuf[eo + 7] = alpha;
      edgeBuf[eo + 8] = width;
      edgeBuf[eo + 9] = dashed;
      ec++;

      if (e.kind !== 'Member') {
        const ao = ac * 9;
        arrowBuf[ao] = s.x;
        arrowBuf[ao + 1] = s.y;
        arrowBuf[ao + 2] = d.x;
        arrowBuf[ao + 3] = d.y;
        arrowBuf[ao + 4] = d.radiusBase;
        arrowBuf[ao + 5] = r;
        arrowBuf[ao + 6] = g;
        arrowBuf[ao + 7] = b;
        arrowBuf[ao + 8] = Math.min(1, alpha * 1.15);
        ac++;
      }
    }

    this.edgeCount = ec;
    this.arrowCount = ac;

    gl.bindBuffer(gl.ARRAY_BUFFER, this.edgeVbo);
    gl.bufferData(gl.ARRAY_BUFFER, edgeBuf.subarray(0, ec * 10), gl.DYNAMIC_DRAW);
    gl.bindBuffer(gl.ARRAY_BUFFER, this.arrowVbo);
    gl.bufferData(gl.ARRAY_BUFFER, arrowBuf.subarray(0, ac * 9), gl.DYNAMIC_DRAW);
  }

  private updateSize() {
    const parent = this.canvas.parentElement;
    const w = parent ? parent.clientWidth : this.canvas.clientWidth;
    const h = parent ? parent.clientHeight : this.canvas.clientHeight;
    if (w <= 0 || h <= 0) return;
    this.cssWidth = w;
    this.cssHeight = h;
    const dpr = window.devicePixelRatio || 1;
    const pw = Math.round(w * dpr);
    const ph = Math.round(h * dpr);
    if (this.canvas.width !== pw || this.canvas.height !== ph) {
      this.canvas.width = pw;
      this.canvas.height = ph;
      this.minimap.width = Math.round(160 * dpr);
      this.minimap.height = Math.round(110 * dpr);
    }
  }

  fitToNodes(ids?: string[]) {
    if (!this.supported || this.nodes.length === 0) return;
    this.updateSize();
    const targetIds = ids && ids.length > 0 ? new Set(ids) : null;
    let minX = Infinity;
    let minY = Infinity;
    let maxX = -Infinity;
    let maxY = -Infinity;
    let count = 0;
    for (const n of this.nodes) {
      if (targetIds && !targetIds.has(n.id)) continue;
      minX = Math.min(minX, n.x);
      minY = Math.min(minY, n.y);
      maxX = Math.max(maxX, n.x);
      maxY = Math.max(maxY, n.y);
      count++;
    }
    if (count === 0) return;
    if (minX === Infinity) return;

    const bw = Math.max(160, maxX - minX) + 180;
    const bh = Math.max(120, maxY - minY) + 140;
    const cx = (minX + maxX) / 2;
    const cy = (minY + maxY) / 2;

    if (count === 1) {
      this.scale = 1.2;
    } else {
      this.scale = Math.min(1.4, Math.max(0.08, Math.min(this.cssWidth / bw, this.cssHeight / bh)));
    }
    this.offsetX = this.cssWidth / 2 - cx * this.scale;
    this.offsetY = this.cssHeight / 2 - cy * this.scale;
    this.needsRender = true;
  }

  zoomBy(factor: number) {
    this.zoomAt(factor, this.cssWidth / 2, this.cssHeight / 2);
  }

  private zoomAt(factor: number, px: number, py: number) {
    const next = Math.max(0.08, Math.min(5, this.scale * factor));
    const wx = (px - this.offsetX) / this.scale;
    const wy = (py - this.offsetY) / this.scale;
    this.scale = next;
    this.offsetX = px - wx * next;
    this.offsetY = py - wy * next;
    this.needsRender = true;
  }

  private tick = () => {
    if (this.disposed) return;
    this.rafId = requestAnimationFrame(this.tick);
    if (!this.needsRender || !this.gl) return;
    this.needsRender = false;
    this.draw();
  };

  private draw() {
    const gl = this.gl!;
    const dpr = window.devicePixelRatio || 1;
    gl.viewport(0, 0, this.canvas.width, this.canvas.height);
    gl.clearColor(0, 0, 0, 0);
    gl.clear(gl.COLOR_BUFFER_BIT);

    // Edges
    if (this.edgeCount > 0) {
      gl.useProgram(this.edgeProg);
      this.setViewUniforms(this.edgeProg);
      gl.bindVertexArray(this.edgeVao);
      gl.drawArraysInstanced(gl.TRIANGLES, 0, 6, this.edgeCount);
    }

    // Arrowheads
    if (this.arrowCount > 0 && this.scale >= 0.4) {
      gl.useProgram(this.arrowProg);
      this.setViewUniforms(this.arrowProg);
      gl.bindVertexArray(this.arrowVao);
      gl.drawArraysInstanced(gl.TRIANGLES, 0, 3, this.arrowCount);
    }

    // Nodes
    if (this.nodes.length > 0) {
      gl.useProgram(this.nodeProg);
      this.setViewUniforms(this.nodeProg);
      gl.uniform1f(gl.getUniformLocation(this.nodeProg, 'u_dark'), this.dark ? 1 : 0);
      gl.bindVertexArray(this.nodeVao);
      gl.drawArraysInstanced(gl.TRIANGLES, 0, 6, this.nodes.length);
    }

    gl.bindVertexArray(null);
    this.updateLabels();
    this.drawMinimap(dpr);
  }

  private setViewUniforms(prog: WebGLProgram) {
    const gl = this.gl!;
    gl.uniform2f(gl.getUniformLocation(prog, 'u_viewport'), this.cssWidth, this.cssHeight);
    gl.uniform2f(gl.getUniformLocation(prog, 'u_offset'), this.offsetX, this.offsetY);
    gl.uniform1f(gl.getUniformLocation(prog, 'u_scale'), this.scale);
  }

  private updateLabels() {
    const margin = 60;
    const candidates: { sx: number; sy: number; r: number; score: number; text: string; rect?: { x: number; y: number } }[] = [];
    for (const n of this.nodes) {
      const sx = n.x * this.scale + this.offsetX;
      const sy = n.y * this.scale + this.offsetY;
      const r = this.nodeScreenRadius(n);
      if (sx < -margin || sy < -margin || sx > this.cssWidth + margin || sy > this.cssHeight + margin) continue;
      const degree = (n.inCalls ?? n.inWeight ?? 0) + (n.outCalls ?? n.outWeight ?? 0) + (n.symbolCount ?? 0) * 0.05;
      const score = (n.id === this.selectedId ? 1e7 : 0) + (n.id === this.hoverId ? 5e6 : 0) + (n.isSeed ? 2e5 : 0) + degree + r * 100;
      candidates.push({
        sx,
        sy,
        r,
        score,
        text: n.label.length > 34 ? n.label.slice(0, 33) + '…' : n.label,
      });
    }
    candidates.sort((a, b) => b.score - a.score);

    const maxLabels = this.scale < 0.35 ? 40 : this.scale < 0.8 ? 70 : 110;
    const placed: { x: number; y: number; w: number; h: number }[] = [];
    const visibleLabels: { text: string; x: number; y: number }[] = [];

    for (const c of candidates) {
      if (visibleLabels.length >= maxLabels) break;
      const w = Math.min(210, c.text.length * 5.8 + 12);
      const h = 19;
      const x = Math.max(4, Math.min(this.cssWidth - w - 4, Math.round(c.sx - w / 2)));
      const y = Math.max(4, Math.min(this.cssHeight - h - 4, Math.round(c.sy + c.r + 5)));
      let overlaps = false;
      for (let i = 0; i < placed.length; i++) {
        const p = placed[i];
        if (x < p.x + p.w + 3 && x + w + 3 > p.x && y < p.y + p.h + 2 && y + h + 2 > p.y) {
          overlaps = true;
          break;
        }
      }
      if (overlaps) continue;
      placed.push({ x, y, w, h });
      c.rect = { x, y };
      visibleLabels.push({ text: c.text, x, y });
    }

    for (let i = 0; i < visibleLabels.length; i++) {
      const item = visibleLabels[i];
      let div = this.labelPool[i];
      if (!div) {
        div = document.createElement('div');
        div.style.position = 'absolute';
        div.style.left = '0';
        div.style.top = '0';
        div.style.pointerEvents = 'none';
        div.style.whiteSpace = 'nowrap';
        div.style.fontSize = '10.5px';
        div.style.lineHeight = '14px';
        div.style.fontFamily = 'var(--font-sans)';
        div.style.borderRadius = '4px';
        div.style.border = '1px solid transparent';
        div.style.padding = '1px 5px';
        div.style.overflow = 'hidden';
        div.style.textOverflow = 'ellipsis';
        div.style.maxWidth = '210px';
        this.labelLayer.appendChild(div);
        this.labelPool.push(div);
      }
      div.style.display = 'block';
      div.style.transform = `translate3d(${item.x}px, ${item.y}px, 0)`;
      div.style.background = this.dark ? 'rgba(18, 20, 26, 0.88)' : 'rgba(255, 255, 255, 0.94)';
      div.style.color = this.dark ? '#e5e7eb' : '#262626';
      div.style.borderColor = this.dark ? 'rgba(255,255,255,0.1)' : 'rgba(0,0,0,0.08)';
      if (div.textContent !== item.text) div.textContent = item.text;
    }

    for (let i = visibleLabels.length; i < this.labelPool.length; i++) {
      this.labelPool[i].style.display = 'none';
    }
  }

  private drawMinimap(dpr: number) {
    const ctx = this.minimap.getContext('2d');
    if (!ctx) return;
    const w = 160;
    const h = 110;
    ctx.save();
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, h);
    if (this.nodes.length === 0) {
      ctx.restore();
      return;
    }

    let minX = Infinity;
    let minY = Infinity;
    let maxX = -Infinity;
    let maxY = -Infinity;
    for (const n of this.nodes) {
      minX = Math.min(minX, n.x);
      minY = Math.min(minY, n.y);
      maxX = Math.max(maxX, n.x);
      maxY = Math.max(maxY, n.y);
    }
    const bw = Math.max(1, maxX - minX);
    const bh = Math.max(1, maxY - minY);
    const s = Math.min((w - 16) / bw, (h - 16) / bh);
    const toMx = (wx: number) => (wx - minX) * s + (w - bw * s) / 2;
    const toMy = (wy: number) => (wy - minY) * s + (h - bh * s) / 2;

    ctx.fillStyle = this.dark ? 'rgba(148, 163, 184, 0.65)' : 'rgba(100, 116, 139, 0.55)';
    for (const n of this.nodes) {
      ctx.fillRect(toMx(n.x) - 1, toMy(n.y) - 1, 2, 2);
    }

    const vx1 = (-this.offsetX / this.scale);
    const vy1 = (-this.offsetY / this.scale);
    const vx2 = ((this.cssWidth - this.offsetX) / this.scale);
    const vy2 = ((this.cssHeight - this.offsetY) / this.scale);
    ctx.strokeStyle = this.dark ? '#60a5fa' : '#2563eb';
    ctx.lineWidth = 1.2;
    ctx.strokeRect(toMx(vx1), toMy(vy1), Math.max(4, (vx2 - vx1) * s), Math.max(4, (vy2 - vy1) * s));
    ctx.restore();
  }

  private downClientX = 0;
  private downClientY = 0;

  private handlePointerDown = (e: PointerEvent) => {
    if (e.button !== 0 && e.button !== 1) return;
    this.canvas.setPointerCapture(e.pointerId);
    const hit = e.button === 0 ? this.hitTest(e.clientX, e.clientY) : null;
    this.pointerMoved = false;
    this.downClientX = e.clientX;
    this.downClientY = e.clientY;
    this.dragStartX = e.clientX;
    this.dragStartY = e.clientY;
    if (hit) {
      this.dragMode = 'node';
      this.dragNode = hit;
      this.nodeStartX = hit.x;
      this.nodeStartY = hit.y;
    } else {
      this.dragMode = 'pan';
    }
    this.canvas.style.cursor = 'grabbing';
  };

  private handlePointerMove = (e: PointerEvent) => {
    if (this.dragMode === 'pan') {
      const stepX = e.clientX - this.dragStartX;
      const stepY = e.clientY - this.dragStartY;
      if (Math.hypot(e.clientX - this.downClientX, e.clientY - this.downClientY) > 4) this.pointerMoved = true;
      this.offsetX += stepX;
      this.offsetY += stepY;
      this.dragStartX = e.clientX;
      this.dragStartY = e.clientY;
      this.needsRender = true;
      return;
    }

    if (this.dragMode === 'node' && this.dragNode) {
      const dx = (e.clientX - this.downClientX) / this.scale;
      const dy = (e.clientY - this.downClientY) / this.scale;
      if (Math.hypot(e.clientX - this.downClientX, e.clientY - this.downClientY) > 4) this.pointerMoved = true;
      if (this.pointerMoved) {
        this.dragNode.x = this.nodeStartX + dx;
        this.dragNode.y = this.nodeStartY + dy;
        this.rebuildSpatialIndex();
        this.rebuildGpuBuffers();
        this.needsRender = true;
      }
      return;
    }

    const hit = this.hitTest(e.clientX, e.clientY);
    const nextHover = hit ? hit.id : null;
    this.canvas.style.cursor = hit ? 'pointer' : 'grab';
    if (nextHover !== this.hoverId) {
      this.hoverId = nextHover;
      this.rebuildGpuBuffers();
      this.needsRender = true;
      this.callbacks.onHover(nextHover, e.clientX, e.clientY);
    } else if (nextHover !== null) {
      this.callbacks.onHover(nextHover, e.clientX, e.clientY);
    }
  };

  private handlePointerUp = (e: PointerEvent) => {
    try { this.canvas.releasePointerCapture(e.pointerId); } catch { }
    const mode = this.dragMode;
    const moved = this.pointerMoved;
    const dragNode = this.dragNode;
    this.dragMode = 'none';
    this.dragNode = null;
    this.canvas.style.cursor = 'grab';

    if (mode === 'node' && dragNode) {
      if (moved) {
        this.callbacks.onNodeMove(dragNode.id, dragNode.x, dragNode.y);
      } else {
        this.callbacks.onSelect(dragNode.id);
      }
    } else if (mode === 'pan' && !moved && e.button === 0) {
      this.callbacks.onSelect(null);
    }
    this.pointerMoved = false;
  };

  private handlePointerLeave = () => {
    if (this.dragMode !== 'none') return;
    if (this.hoverId !== null) {
      this.hoverId = null;
      this.rebuildGpuBuffers();
      this.needsRender = true;
      this.callbacks.onHover(null, 0, 0);
    }
  };

  private handleDoubleClick = (e: MouseEvent) => {
    const hit = this.hitTest(e.clientX, e.clientY);
    if (hit) this.callbacks.onDoubleClick(hit.id);
  };

  private handleWheel = (e: WheelEvent) => {
    e.preventDefault();
    const rect = this.canvas.getBoundingClientRect();
    const factor = Math.exp(-e.deltaY * (e.ctrlKey ? 0.004 : 0.0014));
    this.zoomAt(factor, e.clientX - rect.left, e.clientY - rect.top);
  };

  dispose() {
    this.disposed = true;
    cancelAnimationFrame(this.rafId);
    this.resizeObserver?.disconnect();
    this.canvas.removeEventListener('pointerdown', this.handlePointerDown);
    this.canvas.removeEventListener('pointermove', this.handlePointerMove);
    this.canvas.removeEventListener('pointerup', this.handlePointerUp);
    this.canvas.removeEventListener('pointercancel', this.handlePointerUp);
    this.canvas.removeEventListener('pointerleave', this.handlePointerLeave);
    this.canvas.removeEventListener('dblclick', this.handleDoubleClick);
    this.canvas.removeEventListener('wheel', this.handleWheel);

    const gl = this.gl;
    if (gl) {
      gl.deleteBuffer(this.nodeVbo);
      gl.deleteBuffer(this.edgeVbo);
      gl.deleteBuffer(this.arrowVbo);
      gl.deleteVertexArray(this.nodeVao);
      gl.deleteVertexArray(this.edgeVao);
      gl.deleteVertexArray(this.arrowVao);
      gl.deleteProgram(this.nodeProg);
      gl.deleteProgram(this.edgeProg);
      gl.deleteProgram(this.arrowProg);
    }
    for (const div of this.labelPool) div.remove();
    this.labelPool = [];
  }
}
