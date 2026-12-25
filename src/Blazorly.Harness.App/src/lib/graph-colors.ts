export interface KindStyle {
  label: string;
  hex: string;
  rgb: [number, number, number];
}

function hexToRgb(hex: string): [number, number, number] {
  const clean = hex.replace('#', '');
  return [
    parseInt(clean.slice(0, 2), 16) / 255,
    parseInt(clean.slice(2, 4), 16) / 255,
    parseInt(clean.slice(4, 6), 16) / 255,
  ];
}

function style(label: string, hex: string): KindStyle {
  return { label, hex, rgb: hexToRgb(hex) };
}

export const NODE_KINDS: Record<string, KindStyle> = {
  function: style('Function', '#0ea5e9'),
  method: style('Method', '#3b82f6'),
  class: style('Class', '#8b5cf6'),
  record: style('Record', '#a855f7'),
  interface: style('Interface', '#14b8a6'),
  trait: style('Trait', '#2dd4bf'),
  struct: style('Struct', '#10b981'),
  property: style('Property', '#f59e0b'),
  field: style('Field', '#f97316'),
  variable: style('Variable', '#eab308'),
  constant: style('Constant', '#ca8a04'),
  enum: style('Enum', '#ec4899'),
  enum_member: style('Enum member', '#f472b6'),
  type_alias: style('Type alias', '#a78bfa'),
  component: style('Component', '#f43f5e'),
  namespace: style('Namespace', '#64748b'),
  route: style('Route', '#e11d48'),
  project: style('Package', '#6366f1'),
  module: style('Module', '#0ea5e9'),
};

export const FALLBACK_KIND_STYLE = NODE_KINDS.function;

export function kindStyle(kind: string): KindStyle {
  return NODE_KINDS[kind] ?? FALLBACK_KIND_STYLE;
}

export interface EdgeKindStyle {
  label: string;
  hex: string;
  rgb: [number, number, number];
  defaultOn: boolean;
  hint: string;
}

export const EDGE_KINDS: Record<string, EdgeKindStyle> = {
  Call: { label: 'Calls', hex: '#64748b', rgb: hexToRgb('#64748b'), defaultOn: true, hint: 'Function and method invocations' },
  Instantiate: { label: 'Creates', hex: '#06b6d4', rgb: hexToRgb('#06b6d4'), defaultOn: true, hint: 'Object instantiation (new T / Class())' },
  Implement: {
    label: 'Implements',
    hex: '#14b8a6',
    rgb: hexToRgb('#14b8a6'),
    defaultOn: false,
    hint: 'Type implements interface or trait',
  },
  Inherit: { label: 'Extends', hex: '#8b5cf6', rgb: hexToRgb('#8b5cf6'), defaultOn: false, hint: 'Type extends a base class' },
  References: { label: 'References', hex: '#22c55e', rgb: hexToRgb('#22c55e'), defaultOn: false, hint: 'Symbol references (including route handlers)' },
  Imports: { label: 'Imports', hex: '#eab308', rgb: hexToRgb('#eab308'), defaultOn: false, hint: 'Module and symbol imports' },
  Member: { label: 'Members', hex: '#94a3b8', rgb: hexToRgb('#94a3b8'), defaultOn: true, hint: 'Containment (parent to member)' },
  Architecture: { label: 'Depends on', hex: '#6366f1', rgb: hexToRgb('#6366f1'), defaultOn: true, hint: 'Module dependency strength' },
};

export function edgeStyle(kind: string): EdgeKindStyle {
  return EDGE_KINDS[kind] ?? EDGE_KINDS.Call;
}

export const DEFAULT_EXPLORE_EDGE_KINDS = ['Call', 'Instantiate'];

export function baseRadiusForKind(kind: string, symbolCount?: number): number {
  if (kind === 'project') return 16 + Math.min(10, Math.log2(Math.max(1, symbolCount ?? 20)) * 1.4);
  if (kind === 'module') return 11 + Math.min(8, Math.log2(Math.max(1, symbolCount ?? 20)));
  switch (kind) {
    case 'class':
    case 'record':
      return 10;
    case 'interface':
    case 'trait':
    case 'component':
    case 'enum':
      return 9.5;
    case 'route':
      return 8.5;
    case 'method':
    case 'function':
      return 7.5;
    case 'property':
      return 6.5;
    default:
      return 6;
  }
}
