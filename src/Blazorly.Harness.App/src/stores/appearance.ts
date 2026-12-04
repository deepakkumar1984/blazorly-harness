import { create } from 'zustand';
import { persist } from 'zustand/middleware';

export type ThemeMode = 'system' | 'light' | 'dark';
export type AccentId = 'indigo' | 'teal' | 'emerald' | 'amber' | 'rose' | 'slate';
export type TextSize = 'compact' | 'default' | 'comfortable';

export const ACCENT_PRESETS: { id: AccentId; label: string; swatch: string }[] = [
  { id: 'indigo', label: 'Indigo', swatch: '#4f46e5' },
  { id: 'teal', label: 'Teal', swatch: '#0f766e' },
  { id: 'emerald', label: 'Emerald', swatch: '#047857' },
  { id: 'amber', label: 'Amber', swatch: '#b45309' },
  { id: 'rose', label: 'Rose', swatch: '#be123c' },
  { id: 'slate', label: 'Graphite', swatch: '#334155' },
];

interface AppearanceState {
  theme: ThemeMode;
  accent: AccentId;
  textSize: TextSize;
  reducedMotion: boolean;
  setTheme: (theme: ThemeMode) => void;
  setAccent: (accent: AccentId) => void;
  setTextSize: (size: TextSize) => void;
  setReducedMotion: (reduced: boolean) => void;
  reset: () => void;
}

export function resolveTheme(mode: ThemeMode): 'light' | 'dark' {
  if (mode === 'system') {
    if (typeof window !== 'undefined' && window.matchMedia) {
      return window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
    }
    return 'light';
  }
  return mode;
}

export function applyAppearanceToDocument(state: Pick<AppearanceState, 'theme' | 'accent' | 'textSize' | 'reducedMotion'>) {
  if (typeof document === 'undefined') return;
  const resolved = resolveTheme(state.theme);
  const root = document.documentElement;
  root.classList.toggle('dark', resolved === 'dark');
  root.dataset.theme = resolved;
  root.dataset.accent = state.accent;
  root.dataset.textSize = state.textSize;
  root.classList.toggle('reduce-motion', state.reducedMotion);
}

const DEFAULT_APPEARANCE = {
  theme: 'system' as ThemeMode,
  accent: 'indigo' as AccentId,
  textSize: 'default' as TextSize,
  reducedMotion: false,
};

export const useAppearanceStore = create<AppearanceState>()(
  persist(
    (set) => ({
      ...DEFAULT_APPEARANCE,
      setTheme: (theme) =>
        set((s) => {
          const next = { ...s, theme };
          applyAppearanceToDocument(next);
          return { theme };
        }),
      setAccent: (accent) =>
        set((s) => {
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
      reset: () => {
        applyAppearanceToDocument(DEFAULT_APPEARANCE);
        set(DEFAULT_APPEARANCE);
      },
    }),
    {
      name: 'blazorly.app.appearance',
      onRehydrateStorage: () => (state) => {
        if (state) applyAppearanceToDocument(state);
      },
    },
  ),
);
