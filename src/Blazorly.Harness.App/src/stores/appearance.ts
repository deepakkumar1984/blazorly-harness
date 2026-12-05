import { create } from 'zustand';
import { persist } from 'zustand/middleware';

export type SurfaceThemeId =
  | 'paper'
  | 'linen'
  | 'mist'
  | 'sage'
  | 'obsidian'
  | 'midnight'
  | 'espresso'
  | 'forest';

export type AccentColorId =
  | 'ink'
  | 'cobalt'
  | 'cerulean'
  | 'teal'
  | 'emerald'
  | 'amber'
  | 'terracotta'
  | 'rose'
  | 'indigo'
  | 'plum';

export type TextSize = 'compact' | 'default' | 'comfortable';

export interface SurfaceThemePreset {
  id: SurfaceThemeId;
  label: string;
  description: string;
  mode: 'light' | 'dark';
  preview: {
    canvas: string;
    sidebar: string;
    card: string;
    border: string;
    ink: string;
  };
}

export interface AccentColorPreset {
  id: AccentColorId;
  label: string;
  swatchLight: string;
  swatchDark: string;
}

export const SURFACE_THEMES: readonly SurfaceThemePreset[] = [
  {
    id: 'paper',
    label: 'Craft Paper',
    description: 'Pure white paper & quiet neutral borders',
    mode: 'light',
    preview: {
      canvas: '#ffffff',
      sidebar: '#fafafa',
      card: '#ffffff',
      border: '#e5e5e5',
      ink: '#171717',
    },
  },
  {
    id: 'linen',
    label: 'Warm Linen',
    description: 'Soft editorial parchment & espresso ink',
    mode: 'light',
    preview: {
      canvas: '#fbf9f5',
      sidebar: '#f3eee5',
      card: '#fdfbf7',
      border: '#e4ddd0',
      ink: '#231f1a',
    },
  },
  {
    id: 'mist',
    label: 'Cool Mist',
    description: 'Crisp alpine slate & cool hairlines',
    mode: 'light',
    preview: {
      canvas: '#f8fafc',
      sidebar: '#eff3f8',
      card: '#ffffff',
      border: '#dbe3ee',
      ink: '#0f172a',
    },
  },
  {
    id: 'sage',
    label: 'Sage Studio',
    description: 'Quiet botanical paper & pine ink',
    mode: 'light',
    preview: {
      canvas: '#f6faf7',
      sidebar: '#ecf3ee',
      card: '#fbfdfb',
      border: '#d6e3da',
      ink: '#14241d',
    },
  },
  {
    id: 'obsidian',
    label: 'Obsidian',
    description: 'Carbon dark bench & crisp light ink',
    mode: 'dark',
    preview: {
      canvas: '#0d0e12',
      sidebar: '#13151b',
      card: '#171a22',
      border: '#272c38',
      ink: '#f3f4f6',
    },
  },
  {
    id: 'midnight',
    label: 'Midnight Slate',
    description: 'Deep navy slate & cool steel edges',
    mode: 'dark',
    preview: {
      canvas: '#0b1120',
      sidebar: '#10182b',
      card: '#152036',
      border: '#24344f',
      ink: '#f1f5f9',
    },
  },
  {
    id: 'espresso',
    label: 'Espresso Noir',
    description: 'Warm charcoal roast & cream ink',
    mode: 'dark',
    preview: {
      canvas: '#13110f',
      sidebar: '#1a1714',
      card: '#211d19',
      border: '#342e28',
      ink: '#f5efe6',
    },
  },
  {
    id: 'forest',
    label: 'Forest Night',
    description: 'Deep evergreen slate & pale mint ink',
    mode: 'dark',
    preview: {
      canvas: '#0b1310',
      sidebar: '#111c17',
      card: '#16241e',
      border: '#253930',
      ink: '#ecf5f0',
    },
  },
];

export const ACCENT_COLORS: readonly AccentColorPreset[] = [
  { id: 'ink', label: 'Workbench Ink', swatchLight: '#262626', swatchDark: '#f3f4f6' },
  { id: 'cobalt', label: 'Cobalt', swatchLight: '#1d4ed8', swatchDark: '#3b82f6' },
  { id: 'cerulean', label: 'Cerulean', swatchLight: '#0369a1', swatchDark: '#38bdf8' },
  { id: 'teal', label: 'Teal', swatchLight: '#0f766e', swatchDark: '#14b8a6' },
  { id: 'emerald', label: 'Emerald', swatchLight: '#047857', swatchDark: '#10b981' },
  { id: 'amber', label: 'Ochre', swatchLight: '#b45309', swatchDark: '#f59e0b' },
  { id: 'terracotta', label: 'Terracotta', swatchLight: '#c2410c', swatchDark: '#f97316' },
  { id: 'rose', label: 'Rose', swatchLight: '#be123c', swatchDark: '#f43f5e' },
  { id: 'indigo', label: 'Indigo', swatchLight: '#4338ca', swatchDark: '#6366f1' },
  { id: 'plum', label: 'Plum', swatchLight: '#7e22ce', swatchDark: '#a855f7' },
];

export const DARK_SURFACE_IDS = new Set<SurfaceThemeId>(
  SURFACE_THEMES.filter((t) => t.mode === 'dark').map((t) => t.id),
);

export function isDarkSurface(surface: SurfaceThemeId): boolean {
  return DARK_SURFACE_IDS.has(surface);
}

export function resolveTheme(surface: SurfaceThemeId): 'light' | 'dark' {
  return isDarkSurface(surface) ? 'dark' : 'light';
}

interface AppearanceState {
  surface: SurfaceThemeId;
  accent: AccentColorId;
  textSize: TextSize;
  reducedMotion: boolean;
  setSurface: (surface: SurfaceThemeId) => void;
  setAccent: (accent: AccentColorId) => void;
  setTextSize: (size: TextSize) => void;
  setReducedMotion: (reduced: boolean) => void;
  toggleDarkLight: () => void;
  reset: () => void;
}

const VALID_SURFACES = new Set<string>(SURFACE_THEMES.map((s) => s.id));
const VALID_ACCENTS = new Set<string>(ACCENT_COLORS.map((a) => a.id));

function normalizeSurface(val: unknown): SurfaceThemeId {
  return typeof val === 'string' && VALID_SURFACES.has(val) ? (val as SurfaceThemeId) : 'paper';
}

function normalizeAccent(val: unknown): AccentColorId {
  return typeof val === 'string' && VALID_ACCENTS.has(val) ? (val as AccentColorId) : 'ink';
}

export function applyAppearanceToDocument(
  state: Pick<AppearanceState, 'surface' | 'accent' | 'textSize' | 'reducedMotion'>,
) {
  if (typeof document === 'undefined') return;
  const surface = normalizeSurface(state.surface);
  const accent = normalizeAccent(state.accent);
  const resolved = resolveTheme(surface);
  const root = document.documentElement;
  root.classList.toggle('dark', resolved === 'dark');
  root.dataset.theme = resolved;
  root.dataset.surface = surface;
  root.dataset.accent = accent;
  root.dataset.textSize = state.textSize || 'default';
  root.classList.toggle('reduce-motion', Boolean(state.reducedMotion));
}

let themeTransitionTimer: number | null = null;

function triggerSmoothThemeTransition(reducedMotion: boolean) {
  if (typeof document === 'undefined' || typeof window === 'undefined') return;
  if (reducedMotion || window.matchMedia('(prefers-reduced-motion: reduce)').matches) return;
  const root = document.documentElement;
  root.classList.add('theme-transition');
  if (themeTransitionTimer !== null) window.clearTimeout(themeTransitionTimer);
  themeTransitionTimer = window.setTimeout(() => {
    root.classList.remove('theme-transition');
    themeTransitionTimer = null;
  }, 240);
}

const DEFAULT_APPEARANCE = {
  surface: 'paper' as SurfaceThemeId,
  accent: 'ink' as AccentColorId,
  textSize: 'default' as TextSize,
  reducedMotion: false,
};

export const useAppearanceStore = create<AppearanceState>()(
  persist(
    (set) => ({
      ...DEFAULT_APPEARANCE,
      setSurface: (surface) =>
        set((s) => {
          if (s.surface === surface) return s;
          triggerSmoothThemeTransition(s.reducedMotion);
          const next = { ...s, surface };
          applyAppearanceToDocument(next);
          return { surface };
        }),
      setAccent: (accent) =>
        set((s) => {
          if (s.accent === accent) return s;
          triggerSmoothThemeTransition(s.reducedMotion);
          const next = { ...s, accent };
          applyAppearanceToDocument(next);
          return { accent };
        }),
      setTextSize: (textSize) =>
        set((s) => {
          const next = { ...s, textSize };
          applyAppearanceToDocument(next);
          return { textSize };
        }),
      setReducedMotion: (reducedMotion) =>
        set((s) => {
          const next = { ...s, reducedMotion };
          applyAppearanceToDocument(next);
          return { reducedMotion };
        }),
      toggleDarkLight: () =>
        set((s) => {
          triggerSmoothThemeTransition(s.reducedMotion);
          const surface: SurfaceThemeId = isDarkSurface(s.surface) ? 'paper' : 'obsidian';
          const next = { ...s, surface };
          applyAppearanceToDocument(next);
          return { surface };
        }),
      reset: () => {
        set((s) => {
          triggerSmoothThemeTransition(s.reducedMotion);
          applyAppearanceToDocument(DEFAULT_APPEARANCE);
          return DEFAULT_APPEARANCE;
        });
      },
    }),
    {
      name: 'blazorly.app.appearance',
      merge: (persisted, current) => {
        const raw = (persisted as Partial<AppearanceState> | undefined) ?? {};
        return {
          ...current,
          surface: normalizeSurface(raw.surface),
          accent: normalizeAccent(raw.accent),
          textSize:
            raw.textSize === 'compact' || raw.textSize === 'default' || raw.textSize === 'comfortable'
              ? raw.textSize
              : current.textSize,
          reducedMotion: Boolean(raw.reducedMotion),
        };
      },
      onRehydrateStorage: () => (state) => {
        if (state) applyAppearanceToDocument(state);
      },
    },
  ),
);
