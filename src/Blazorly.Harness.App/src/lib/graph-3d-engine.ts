import * as THREE from 'three';
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js';
import type { CanvasGraphEdge, PositionedCanvasNode } from './graph-canvas';
import { baseRadiusForKind, edgeStyle, kindStyle } from './graph-colors';

interface Graph3DCallbacks {
  onSelect: (id: string | null) => void;
  onDoubleClick: (id: string) => void;
  onHover: (id: string | null, clientX: number, clientY: number) => void;
}

interface SceneNode extends PositionedCanvasNode {
  position: THREE.Vector3;
  radius: number;
  degree: number;
}

interface CameraDestination {
  position: THREE.Vector3;
  target: THREE.Vector3;
}

const UP = new THREE.Vector3(0, 1, 0);
const MAX_PULSES = 64;

function hashId(id: string): number {
  let hash = 2166136261;
  for (let i = 0; i < id.length; i++) {
    hash ^= id.charCodeAt(i);
    hash = Math.imul(hash, 16777619);
  }
  return hash >>> 0;
}

export class Graph3DEngine {
  readonly supported: boolean;

  private renderer: THREE.WebGLRenderer | null = null;
  private controls: OrbitControls | null = null;
  private scene = new THREE.Scene();
  private camera = new THREE.PerspectiveCamera(46, 1, 0.1, 20000);
  private raycaster = new THREE.Raycaster();
  private pointer = new THREE.Vector2();
  private resizeObserver: ResizeObserver | null = null;

  private nodes: SceneNode[] = [];
  private nodeMap = new Map<string, SceneNode>();
  private edges: CanvasGraphEdge[] = [];
  private displayNodes: SceneNode[] = [];
  private connected = new Set<string>();
  private selectedId: string | null = null;
  private hoverId: string | null = null;
  private isolate = false;
  private dark: boolean;
  private autoRotate = false;
  private reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  private nodeMesh: THREE.InstancedMesh | null = null;
  private arrowMesh: THREE.InstancedMesh | null = null;
  private focusEdgeMesh: THREE.InstancedMesh | null = null;
  private pulseMesh: THREE.InstancedMesh | null = null;
  private lineSegments: THREE.LineSegments | null = null;
  private grid: THREE.GridHelper | null = null;
  private selectionRing: THREE.Mesh;
  private selectionLight: THREE.PointLight;
  private activeEdges: CanvasGraphEdge[] = [];

  private nodeGeometry = new THREE.SphereGeometry(1, 20, 14);
  private arrowGeometry = new THREE.ConeGeometry(1, 1, 7);
  private focusEdgeGeometry = new THREE.CylinderGeometry(0.7, 0.7, 1, 7, 1, true);
  private pulseGeometry = new THREE.SphereGeometry(1, 8, 6);
  private nodeMaterial = new THREE.MeshStandardMaterial({ roughness: 0.38, metalness: 0.08 });
  private arrowMaterial = new THREE.MeshBasicMaterial({ transparent: true, opacity: 0.86, depthWrite: false });
  private focusEdgeMaterial = new THREE.MeshBasicMaterial({ transparent: true, opacity: 0.74, depthWrite: false });
  private pulseMaterial = new THREE.MeshBasicMaterial({ transparent: true, opacity: 0.95, depthWrite: false });
  private lineMaterial = new THREE.LineBasicMaterial({ vertexColors: true, transparent: true, opacity: 0.84, depthWrite: false });

  private labelPool: HTMLDivElement[] = [];
  private rafId = 0;
  private disposed = false;
  private cssWidth = 800;
  private cssHeight = 600;
  private cameraDestination: CameraDestination | null = null;
  private downX = 0;
  private downY = 0;
  private lastFrame = 0;
  private matrix = new THREE.Matrix4();
  private quaternion = new THREE.Quaternion();
  private scale = new THREE.Vector3();
  private projected = new THREE.Vector3();

  constructor(
    private canvas: HTMLCanvasElement,
    private labelLayer: HTMLDivElement,
    private callbacks: Graph3DCallbacks,
    dark: boolean,
  ) {
    this.dark = dark;
    this.selectionRing = new THREE.Mesh(
      new THREE.TorusGeometry(1, 0.055, 8, 64),
      new THREE.MeshBasicMaterial({ color: '#dff7ff', transparent: true, opacity: 0.9, depthTest: false }),
    );
    this.selectionRing.visible = false;
    this.selectionRing.renderOrder = 20;
    this.scene.add(this.selectionRing);
    this.selectionLight = new THREE.PointLight('#78dcff', 32, 260, 1.6);
    this.scene.add(this.selectionLight);

    try {
      this.renderer = new THREE.WebGLRenderer({ canvas, antialias: true, alpha: false, powerPreference: 'high-performance' });
      this.renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 1.75));
      this.renderer.outputColorSpace = THREE.SRGBColorSpace;
      this.renderer.toneMapping = THREE.ACESFilmicToneMapping;
      this.renderer.toneMappingExposure = dark ? 1.25 : 0.95;
      this.supported = true;
    } catch {
      this.supported = false;
      return;
    }

    this.controls = new OrbitControls(this.camera, canvas);
    this.controls.enableDamping = true;
    this.controls.dampingFactor = 0.075;
    this.controls.rotateSpeed = 0.58;
    this.controls.panSpeed = 0.72;
    this.controls.zoomSpeed = 0.85;
    this.controls.minDistance = 24;
    this.controls.maxDistance = 8000;
    this.controls.autoRotateSpeed = 0.62;
    this.controls.addEventListener('start', this.cancelCameraDestination);

    this.scene.add(new THREE.HemisphereLight(dark ? '#b9e7ff' : '#ffffff', dark ? '#11182b' : '#91a4ba', dark ? 2 : 1.65));
    const key = new THREE.DirectionalLight('#ffffff', dark ? 3.4 : 2.2);
    key.position.set(300, 500, 450);
    this.scene.add(key);
    const rim = new THREE.DirectionalLight('#7c6cff', dark ? 2.1 : 1);
    rim.position.set(-350, -100, -300);
    this.scene.add(rim);

    this.applyTheme();
    canvas.addEventListener('pointerdown', this.handlePointerDown);
    canvas.addEventListener('pointermove', this.handlePointerMove);
    canvas.addEventListener('pointerup', this.handlePointerUp);
    canvas.addEventListener('pointerleave', this.handlePointerLeave);
    canvas.addEventListener('dblclick', this.handleDoubleClick);

    this.resizeObserver = new ResizeObserver(this.updateSize);
    this.resizeObserver.observe(canvas.parentElement ?? canvas);
    this.updateSize();
    this.camera.position.set(360, 260, 480);
    this.controls.target.set(0, 0, 0);
    this.rafId = requestAnimationFrame(this.tick);
  }

  setData(nodes: PositionedCanvasNode[], edges: CanvasGraphEdge[]) {
    if (!this.supported) return;
    const previous = new Map(this.nodes.map((n) => [n.id, n.position.clone()]));
    const degree = new Map<string, number>();
    for (const edge of edges) {
      degree.set(edge.src, (degree.get(edge.src) ?? 0) + 1);
      degree.set(edge.dst, (degree.get(edge.dst) ?? 0) + 1);
    }
    const depthSpread = Math.max(220, Math.min(700, Math.sqrt(Math.max(1, nodes.length)) * 50));
    const planarScale = nodes.length > 500 ? 0.82 : 1;

    this.nodes = nodes.map((node, index) => {
      const hash = hashId(node.id);
      const old = previous.get(node.id);
      const z = (((hash & 0xffff) / 0xffff) - 0.5) * depthSpread * 2;
      const position = old ?? new THREE.Vector3(node.x * planarScale, node.y * planarScale, z);
      if (!old && nodes.length <= 3) position.z = (index - (nodes.length - 1) / 2) * 55;
      const d = degree.get(node.id) ?? 0;
      return {
        ...node,
        position,
        degree: d,
        radius: baseRadiusForKind(node.kind, node.symbolCount) * 0.92 + Math.min(5, Math.log2(d + 1) * 0.9),
      };
    });
    this.nodeMap = new Map(this.nodes.map((n) => [n.id, n]));
    this.edges = edges.filter((e) => this.nodeMap.has(e.src) && this.nodeMap.has(e.dst) && e.src !== e.dst);
    this.allocateMeshes();
    this.rebuildScene();
  }

  setSelected(id: string | null) {
    if (this.selectedId === id) return;
    this.selectedId = id;
    this.rebuildScene();
  }

  setIsolate(value: boolean) {
    if (this.isolate === value) return;
    this.isolate = value;
    this.rebuildScene();
  }

  setAutoRotate(value: boolean) {
    this.autoRotate = value;
    if (this.controls) this.controls.autoRotate = value && !this.reducedMotion;
  }

  setReducedMotion(value: boolean) {
    this.reducedMotion = value;
    if (this.controls) {
      this.controls.autoRotate = this.autoRotate && !value;
      this.controls.enableDamping = !value;
    }
    this.rebuildScene();
  }

  setTheme(dark: boolean) {
    if (this.dark === dark) return;
    this.dark = dark;
    if (this.renderer) this.renderer.toneMappingExposure = dark ? 1.25 : 0.95;
    this.applyTheme();
    this.rebuildScene();
  }

  private applyTheme() {
    const background = this.dark ? '#070b14' : '#eaf0f6';
    this.scene.background = new THREE.Color(background);
    this.scene.fog = new THREE.FogExp2(background, this.dark ? 0.0005 : 0.00042);
    if (this.grid) {
      this.scene.remove(this.grid);
      this.grid.geometry.dispose();
      const material = this.grid.material;
      if (Array.isArray(material)) material.forEach((m) => m.dispose());
      else material.dispose();
    }
    this.grid = new THREE.GridHelper(5000, 80, this.dark ? '#25334c' : '#b8c7d6', this.dark ? '#131e31' : '#d5e0e9');
    this.grid.position.y = -520;
    const gridMaterial = this.grid.material as THREE.Material;
    gridMaterial.transparent = true;
    gridMaterial.opacity = this.dark ? 0.48 : 0.68;
    this.scene.add(this.grid);
  }

  private allocateMeshes() {
    if (this.nodeMesh) {
      this.scene.remove(this.nodeMesh);
      this.nodeMesh.dispose();
    }
    if (this.arrowMesh) {
      this.scene.remove(this.arrowMesh);
      this.arrowMesh.dispose();
    }
    if (this.focusEdgeMesh) {
      this.scene.remove(this.focusEdgeMesh);
      this.focusEdgeMesh.dispose();
    }
    if (this.lineSegments) {
      this.scene.remove(this.lineSegments);
      this.lineSegments.geometry.dispose();
    }

    this.nodeMesh = new THREE.InstancedMesh(this.nodeGeometry, this.nodeMaterial, Math.max(1, this.nodes.length));
    this.nodeMesh.instanceMatrix.setUsage(THREE.DynamicDrawUsage);
    this.nodeMesh.frustumCulled = false;
    this.scene.add(this.nodeMesh);

    this.arrowMesh = new THREE.InstancedMesh(this.arrowGeometry, this.arrowMaterial, Math.max(1, this.edges.length));
    this.arrowMesh.instanceMatrix.setUsage(THREE.DynamicDrawUsage);
    this.arrowMesh.frustumCulled = false;
    this.scene.add(this.arrowMesh);

    this.focusEdgeMesh = new THREE.InstancedMesh(this.focusEdgeGeometry, this.focusEdgeMaterial, Math.max(1, this.edges.length));
    this.focusEdgeMesh.instanceMatrix.setUsage(THREE.DynamicDrawUsage);
    this.focusEdgeMesh.frustumCulled = false;
    this.scene.add(this.focusEdgeMesh);

    if (!this.pulseMesh) {
      this.pulseMesh = new THREE.InstancedMesh(this.pulseGeometry, this.pulseMaterial, MAX_PULSES);
      this.pulseMesh.instanceMatrix.setUsage(THREE.DynamicDrawUsage);
      this.pulseMesh.frustumCulled = false;
      this.scene.add(this.pulseMesh);
    }

    const geometry = new THREE.BufferGeometry();
    geometry.setAttribute('position', new THREE.BufferAttribute(new Float32Array(this.edges.length * 6), 3));
    geometry.setAttribute('color', new THREE.BufferAttribute(new Float32Array(this.edges.length * 6), 3));
    this.lineSegments = new THREE.LineSegments(geometry, this.lineMaterial);
    this.lineSegments.frustumCulled = false;
    this.scene.add(this.lineSegments);
  }

  private rebuildScene() {
    if (!this.supported || !this.nodeMesh || !this.arrowMesh || !this.focusEdgeMesh || !this.lineSegments) return;
    const activeId = this.hoverId ?? this.selectedId;
    this.connected = new Set<string>();
    if (activeId) {
      this.connected.add(activeId);
      for (const edge of this.edges) {
        if (edge.src === activeId) this.connected.add(edge.dst);
        if (edge.dst === activeId) this.connected.add(edge.src);
      }
    }
    const focusId = this.selectedId;
    const isolated = this.isolate && focusId !== null;
    const isolateSet = new Set<string>();
    if (isolated && focusId) {
      isolateSet.add(focusId);
      for (const edge of this.edges) {
        if (edge.src === focusId) isolateSet.add(edge.dst);
        if (edge.dst === focusId) isolateSet.add(edge.src);
      }
    }
    this.displayNodes = isolated ? this.nodes.filter((n) => isolateSet.has(n.id)) : [...this.nodes];
    const background = new THREE.Color(this.dark ? '#070b14' : '#eaf0f6');

    this.nodeMesh.count = this.displayNodes.length;
    this.displayNodes.forEach((node, index) => {
      const selected = node.id === this.selectedId;
      const hovered = node.id === this.hoverId;
      const related = !activeId || this.connected.has(node.id);
      const factor = selected ? 1.48 : hovered ? 1.34 : activeId && related ? 1.12 : activeId ? 0.72 : 1;
      this.scale.setScalar(node.radius * factor);
      this.matrix.compose(node.position, new THREE.Quaternion(), this.scale);
      this.nodeMesh!.setMatrixAt(index, this.matrix);
      const color = new THREE.Color(kindStyle(node.kind).hex);
      if (!related) color.lerp(background, this.dark ? 0.88 : 0.8);
      else if (selected || hovered) color.lerp(new THREE.Color('#ffffff'), 0.2);
      this.nodeMesh!.setColorAt(index, color);
    });
    this.nodeMesh.instanceMatrix.needsUpdate = true;
    if (this.nodeMesh.instanceColor) this.nodeMesh.instanceColor.needsUpdate = true;
    this.nodeMesh.computeBoundingSphere();

    const positions = this.lineSegments.geometry.getAttribute('position') as THREE.BufferAttribute;
    const colors = this.lineSegments.geometry.getAttribute('color') as THREE.BufferAttribute;
    let lineCount = 0;
    let arrowCount = 0;
    this.activeEdges = [];
    const tempDirection = new THREE.Vector3();
    const tempMid = new THREE.Vector3();

    for (const edge of this.edges) {
      const incident = activeId !== null && (edge.src === activeId || edge.dst === activeId);
      const selectedIncident = focusId !== null && (edge.src === focusId || edge.dst === focusId);
      if (isolated && !selectedIncident) continue;
      const source = this.nodeMap.get(edge.src)!;
      const target = this.nodeMap.get(edge.dst)!;
      const baseColor = new THREE.Color(edge.kind === 'Architecture' ? edgeStyle('Architecture').hex : edgeStyle(edge.kind).hex);
      const lineColor = baseColor.clone();
      if (activeId && !incident) lineColor.lerp(background, this.dark ? 0.9 : 0.82);
      else if (!activeId) lineColor.lerp(background, this.dark ? 0.32 : 0.12);

      positions.setXYZ(lineCount * 2, source.position.x, source.position.y, source.position.z);
      positions.setXYZ(lineCount * 2 + 1, target.position.x, target.position.y, target.position.z);
      colors.setXYZ(lineCount * 2, lineColor.r, lineColor.g, lineColor.b);
      colors.setXYZ(lineCount * 2 + 1, lineColor.r, lineColor.g, lineColor.b);
      lineCount++;

      tempDirection.subVectors(target.position, source.position);
      const length = tempDirection.length();
      if (length < 0.001) continue;
      tempDirection.normalize();
      this.quaternion.setFromUnitVectors(UP, tempDirection);
      const arrowPosition = target.position.clone().addScaledVector(tempDirection, -(target.radius + 5));
      const arrowSize = incident ? 3.8 : 2.4;
      this.scale.set(arrowSize, arrowSize * 2.2, arrowSize);
      this.matrix.compose(arrowPosition, this.quaternion, this.scale);
      this.arrowMesh.setMatrixAt(arrowCount, this.matrix);
      this.arrowMesh.setColorAt(arrowCount, lineColor);
      arrowCount++;

      if (incident) {
        this.activeEdges.push(edge);
        tempMid.addVectors(source.position, target.position).multiplyScalar(0.5);
        this.scale.set(1, length, 1);
        this.matrix.compose(tempMid, this.quaternion, this.scale);
        this.focusEdgeMesh.setMatrixAt(this.activeEdges.length - 1, this.matrix);
        this.focusEdgeMesh.setColorAt(this.activeEdges.length - 1, baseColor);
      }
    }

    positions.needsUpdate = true;
    colors.needsUpdate = true;
    this.lineSegments.geometry.setDrawRange(0, lineCount * 2);
    this.arrowMesh.count = arrowCount;
    this.arrowMesh.instanceMatrix.needsUpdate = true;
    if (this.arrowMesh.instanceColor) this.arrowMesh.instanceColor.needsUpdate = true;
    this.focusEdgeMesh.count = this.activeEdges.length;
    this.focusEdgeMesh.instanceMatrix.needsUpdate = true;
    if (this.focusEdgeMesh.instanceColor) this.focusEdgeMesh.instanceColor.needsUpdate = true;

    if (this.pulseMesh) {
      this.pulseMesh.count = this.reducedMotion ? 0 : Math.min(MAX_PULSES, this.activeEdges.length);
      for (let i = 0; i < this.pulseMesh.count; i++) {
        this.pulseMesh.setColorAt(i, new THREE.Color(edgeStyle(this.activeEdges[i].kind).hex).lerp(new THREE.Color('#ffffff'), 0.48));
      }
      if (this.pulseMesh.instanceColor) this.pulseMesh.instanceColor.needsUpdate = true;
    }

    const selected = this.selectedId ? this.nodeMap.get(this.selectedId) : null;
    this.selectionRing.visible = Boolean(selected && this.displayNodes.includes(selected));
    if (selected) {
      this.selectionRing.position.copy(selected.position);
      this.selectionLight.position.copy(selected.position).add(new THREE.Vector3(0, 20, 25));
      this.selectionLight.color.set(kindStyle(selected.kind).hex);
    }
    this.updateLabels();
  }

  private updateSize = () => {
    if (!this.renderer) return;
    const parent = this.canvas.parentElement;
    const width = parent?.clientWidth ?? this.canvas.clientWidth;
    const height = parent?.clientHeight ?? this.canvas.clientHeight;
    if (width <= 0 || height <= 0) return;
    const previousWidth = this.cssWidth;
    this.cssWidth = width;
    this.cssHeight = height;
    this.renderer.setSize(width, height, false);
    this.camera.aspect = width / height;
    this.camera.updateProjectionMatrix();
    if (previousWidth > 0 && Math.abs(previousWidth - width) > 100 && this.nodes.length > 0) this.fitToNodes();
  };

  fitToNodes(ids?: string[]) {
    if (!this.controls || this.nodes.length === 0) return;
    const idSet = ids && ids.length > 0 ? new Set(ids) : null;
    const pool = this.isolate && this.displayNodes.length > 0 ? this.displayNodes : this.nodes;
    const targets = pool.filter((n) => !idSet || idSet.has(n.id));
    if (targets.length === 0) return;
    const box = new THREE.Box3();
    for (const node of targets) box.expandByPoint(node.position);
    const center = box.getCenter(new THREE.Vector3());
    const size = box.getSize(new THREE.Vector3());
    const maxDim = Math.max(size.x, size.y, size.z, targets.length === 1 ? 180 : 150);
    const aspectPenalty = Math.max(1, 0.9 / this.camera.aspect);
    const distance = Math.max(130, (maxDim / (2 * Math.tan(THREE.MathUtils.degToRad(this.camera.fov * 0.5)))) * 1.12 * aspectPenalty);
    const direction = this.camera.position.clone().sub(this.controls.target);
    if (direction.lengthSq() < 0.01) direction.set(1, 0.65, 1);
    direction.normalize();
    if (Math.abs(direction.y) < 0.15) direction.y = 0.3;
    direction.normalize();
    this.cameraDestination = { position: center.clone().addScaledVector(direction, distance), target: center };
    this.camera.near = Math.max(0.1, distance / 1500);
    this.camera.far = Math.max(12000, distance * 12);
    this.camera.updateProjectionMatrix();
    this.controls.maxDistance = Math.max(8000, distance * 5);
    if (this.grid) this.grid.position.set(center.x, box.min.y - 160, center.z);
  }

  focusNode(id: string) {
    const ids = [id];
    for (const edge of this.edges) {
      if (edge.src === id) ids.push(edge.dst);
      if (edge.dst === id) ids.push(edge.src);
    }
    this.fitToNodes(ids);
  }

  resetView() {
    this.fitToNodes();
  }

  zoomBy(factor: number) {
    if (!this.controls) return;
    const offset = this.camera.position.clone().sub(this.controls.target);
    const nextLength = THREE.MathUtils.clamp(offset.length() / factor, this.controls.minDistance, this.controls.maxDistance);
    offset.setLength(nextLength);
    this.camera.position.copy(this.controls.target).add(offset);
    this.controls.update();
  }

  private cancelCameraDestination = () => {
    this.cameraDestination = null;
  };

  private pick(clientX: number, clientY: number): SceneNode | null {
    if (!this.nodeMesh || this.displayNodes.length === 0) return null;
    const rect = this.canvas.getBoundingClientRect();
    this.pointer.set(((clientX - rect.left) / rect.width) * 2 - 1, -((clientY - rect.top) / rect.height) * 2 + 1);
    this.raycaster.setFromCamera(this.pointer, this.camera);
    const hit = this.raycaster.intersectObject(this.nodeMesh, false)[0];
    return hit?.instanceId !== undefined ? this.displayNodes[hit.instanceId] ?? null : null;
  }

  private handlePointerDown = (event: PointerEvent) => {
    this.downX = event.clientX;
    this.downY = event.clientY;
  };

  private handlePointerMove = (event: PointerEvent) => {
    if (event.buttons !== 0) {
      if (this.hoverId) {
        this.hoverId = null;
        this.callbacks.onHover(null, 0, 0);
        this.rebuildScene();
      }
      return;
    }
    const hit = this.pick(event.clientX, event.clientY);
    const next = hit?.id ?? null;
    this.canvas.style.cursor = next ? 'pointer' : 'grab';
    if (next !== this.hoverId) {
      this.hoverId = next;
      this.rebuildScene();
    }
    this.callbacks.onHover(next, event.clientX, event.clientY);
  };

  private handlePointerUp = (event: PointerEvent) => {
    if (event.button !== 0 || Math.hypot(event.clientX - this.downX, event.clientY - this.downY) > 5) return;
    const hit = this.pick(event.clientX, event.clientY);
    this.callbacks.onSelect(hit?.id ?? null);
  };

  private handlePointerLeave = () => {
    if (!this.hoverId) return;
    this.hoverId = null;
    this.callbacks.onHover(null, 0, 0);
    this.rebuildScene();
  };

  private handleDoubleClick = (event: MouseEvent) => {
    const hit = this.pick(event.clientX, event.clientY);
    if (hit) this.callbacks.onDoubleClick(hit.id);
  };

  private updateLabels() {
    if (!this.controls) return;
    const activeId = this.hoverId ?? this.selectedId;
    const candidates: { node: SceneNode; x: number; y: number; score: number }[] = [];
    for (const node of this.displayNodes) {
      this.projected.copy(node.position).project(this.camera);
      if (this.projected.z < -1 || this.projected.z > 1 || Math.abs(this.projected.x) > 1.12 || Math.abs(this.projected.y) > 1.12) continue;
      const selected = node.id === this.selectedId;
      const hovered = node.id === this.hoverId;
      const connected = activeId !== null && this.connected.has(node.id);
      const score = (selected ? 1e9 : 0) + (hovered ? 5e8 : 0) + (connected ? 1e6 : 0) + (node.isSeed ? 5e5 : 0) + node.degree * 100 + (node.symbolCount ?? 0) * 0.02;
      candidates.push({
        node,
        x: (this.projected.x * 0.5 + 0.5) * this.cssWidth,
        y: (-this.projected.y * 0.5 + 0.5) * this.cssHeight,
        score,
      });
    }
    candidates.sort((a, b) => b.score - a.score);
    const placed: { x: number; y: number; w: number; h: number }[] = [];
    let labelIndex = 0;
    const maxLabels = this.isolate ? 70 : 44;
    for (const candidate of candidates) {
      if (labelIndex >= maxLabels) break;
      const text = candidate.node.label.length > 30 ? `${candidate.node.label.slice(0, 29)}…` : candidate.node.label;
      const width = Math.min(210, text.length * 6.1 + 16);
      const height = 21;
      const x = Math.max(6, Math.min(this.cssWidth - width - 6, candidate.x - width / 2));
      const y = Math.max(6, Math.min(this.cssHeight - height - 6, candidate.y + candidate.node.radius + 7));
      if (placed.some((p) => x < p.x + p.w + 4 && x + width + 4 > p.x && y < p.y + p.h + 3 && y + height + 3 > p.y)) continue;
      placed.push({ x, y, w: width, h: height });
      let label = this.labelPool[labelIndex];
      if (!label) {
        label = document.createElement('div');
        label.style.position = 'absolute';
        label.style.left = '0';
        label.style.top = '0';
        label.style.pointerEvents = 'none';
        label.style.whiteSpace = 'nowrap';
        label.style.fontSize = '10.5px';
        label.style.lineHeight = '15px';
        label.style.fontFamily = 'var(--font-sans)';
        label.style.borderRadius = '5px';
        label.style.border = '1px solid';
        label.style.padding = '2px 6px';
        label.style.overflow = 'hidden';
        label.style.textOverflow = 'ellipsis';
        label.style.maxWidth = '210px';
        label.style.boxShadow = '0 3px 12px rgba(0,0,0,0.16)';
        this.labelLayer.appendChild(label);
        this.labelPool.push(label);
      }
      const emphasized = candidate.node.id === activeId;
      label.style.display = 'block';
      label.style.transform = `translate3d(${Math.round(x)}px, ${Math.round(y)}px, 0)`;
      label.style.background = this.dark ? (emphasized ? 'rgba(20,31,51,0.96)' : 'rgba(9,14,25,0.86)') : 'rgba(255,255,255,0.92)';
      label.style.color = this.dark ? (emphasized ? '#ffffff' : '#dbe7f5') : '#172235';
      label.style.borderColor = emphasized ? kindStyle(candidate.node.kind).hex : this.dark ? 'rgba(157,181,213,0.2)' : 'rgba(61,85,112,0.16)';
      if (label.textContent !== text) label.textContent = text;
      labelIndex++;
    }
    for (let i = labelIndex; i < this.labelPool.length; i++) this.labelPool[i].style.display = 'none';
  }

  private tick = (time: number) => {
    if (this.disposed) return;
    this.rafId = requestAnimationFrame(this.tick);
    if (!this.renderer || !this.controls || time - this.lastFrame < 1000 / 45) return;
    this.lastFrame = time;

    if (this.cameraDestination) {
      if (this.reducedMotion) {
        this.camera.position.copy(this.cameraDestination.position);
        this.controls.target.copy(this.cameraDestination.target);
        this.cameraDestination = null;
      } else {
        this.camera.position.lerp(this.cameraDestination.position, 0.095);
        this.controls.target.lerp(this.cameraDestination.target, 0.095);
        if (this.camera.position.distanceTo(this.cameraDestination.position) < 0.35 && this.controls.target.distanceTo(this.cameraDestination.target) < 0.35) {
          this.camera.position.copy(this.cameraDestination.position);
          this.controls.target.copy(this.cameraDestination.target);
          this.cameraDestination = null;
        }
      }
    }
    this.controls.update();

    if (this.selectionRing.visible) {
      const selected = this.selectedId ? this.nodeMap.get(this.selectedId) : null;
      if (selected) {
        this.selectionRing.quaternion.copy(this.camera.quaternion);
        const breathing = this.reducedMotion ? 0 : Math.sin(time * 0.003) * 0.07;
        this.selectionRing.scale.setScalar(selected.radius * (1.85 + breathing));
      }
    }

    if (this.pulseMesh && this.pulseMesh.count > 0) {
      for (let i = 0; i < this.pulseMesh.count; i++) {
        const edge = this.activeEdges[i];
        const source = this.nodeMap.get(edge.src);
        const target = this.nodeMap.get(edge.dst);
        if (!source || !target) continue;
        const t = (time * 0.00022 + i * 0.173) % 1;
        const position = source.position.clone().lerp(target.position, t);
        const pulseScale = 2.1 + Math.sin(t * Math.PI) * 1.2;
        this.matrix.compose(position, new THREE.Quaternion(), this.scale.setScalar(pulseScale));
        this.pulseMesh.setMatrixAt(i, this.matrix);
      }
      this.pulseMesh.instanceMatrix.needsUpdate = true;
    }

    this.updateLabels();
    this.renderer.render(this.scene, this.camera);
  };

  dispose() {
    this.disposed = true;
    cancelAnimationFrame(this.rafId);
    this.resizeObserver?.disconnect();
    this.controls?.removeEventListener('start', this.cancelCameraDestination);
    this.controls?.dispose();
    this.canvas.removeEventListener('pointerdown', this.handlePointerDown);
    this.canvas.removeEventListener('pointermove', this.handlePointerMove);
    this.canvas.removeEventListener('pointerup', this.handlePointerUp);
    this.canvas.removeEventListener('pointerleave', this.handlePointerLeave);
    this.canvas.removeEventListener('dblclick', this.handleDoubleClick);
    this.scene.traverse((object) => {
      if (object instanceof THREE.Mesh || object instanceof THREE.LineSegments || object instanceof THREE.GridHelper) {
        object.geometry.dispose();
        const materials = Array.isArray(object.material) ? object.material : [object.material];
        materials.forEach((material) => material.dispose());
      }
    });
    this.nodeMesh?.dispose();
    this.arrowMesh?.dispose();
    this.focusEdgeMesh?.dispose();
    this.pulseMesh?.dispose();
    this.renderer?.dispose();
    for (const label of this.labelPool) label.remove();
    this.labelPool = [];
  }
}
