import { useEffect, useMemo, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Loader2, Plus, RotateCcw, Trash2, X } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { CatalogProviderDto, ModelInfoDto, ProviderSummaryDto, SettingsSnapshot } from '@/api/types';
import {
  HoldToDeleteButton,
  PasswordFieldInput,
  SearchInput,
  SelectFieldInput,
  ThreeDButton,
  type SelectFieldOption,
} from '@/components/opensource-ui';
import {
  AlertDialog,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from '@/components/ui/alert-dialog';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Textarea } from '@/components/ui/textarea';
import { cn, formatTokenInput, parseTokenCount } from '@/lib/utils';

const MODEL_CTX_MIN = 1_024;
const MODEL_CTX_MAX = 100_000_000;
const MODEL_OUT_MIN = 256;
const MODEL_OUT_MAX = 10_000_000;

interface ModelLimitDraft {
  ctx: string;
  out: string;
  edited: boolean;
}

function buildLimitDrafts(models: readonly ModelInfoDto[]): Record<string, ModelLimitDraft> {
  const next: Record<string, ModelLimitDraft> = {};
  for (const m of models) {
    next[m.id] = {
      ctx: formatTokenInput(m.contextWindowTokens),
      out: formatTokenInput(m.maxOutputTokens),
      edited: Boolean(m.manualLimits),
    };
  }
  return next;
}

function parseOptionalLimit(
  raw: string,
  min: number,
  max: number,
): { ok: true; value: number | null } | { ok: false } {
  const trimmed = raw.trim();
  if (trimmed === '') return { ok: true, value: null };
  const parsed = parseTokenCount(trimmed);
  if (parsed === null || parsed <= 0) return { ok: false };
  return { ok: true, value: Math.min(max, Math.max(min, parsed)) };
}

interface ProvidersSectionProps {
  settings: SettingsSnapshot;
  disabled?: boolean;
}

function formatCategoryLabel(cat: string): string {
  if (!cat) return 'Providers';
  return cat.charAt(0).toUpperCase() + cat.slice(1).replace(/[-_]/g, ' ');
}

export function ProvidersSection({ settings, disabled }: ProvidersSectionProps) {
  const queryClient = useQueryClient();

  const [providerModalOpen, setProviderModalOpen] = useState(false);
  const [editingProvider, setEditingProvider] = useState<ProviderSummaryDto | null>(null);
  const [removeTarget, setRemoveTarget] = useState<ProviderSummaryDto | null>(null);
  const [discoveringId, setDiscoveringId] = useState<string | null>(null);

  const refreshAll = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['settings'] }),
      queryClient.invalidateQueries({ queryKey: ['system-info'] }),
      queryClient.invalidateQueries({ queryKey: ['session-snapshot'] }),
    ]);
  };

  const handleDefaultProviderChange = async (providerId: string) => {
    try {
      await api.updateSettings({ activeProvider: providerId });
      await refreshAll();
      toast.success('Default provider updated');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to update default provider');
    }
  };

  const handleDefaultModelChange = async (modelId: string) => {
    try {
      await api.updateSettings({ activeModel: modelId });
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['settings'] }),
        queryClient.invalidateQueries({ queryKey: ['session-snapshot'] }),
      ]);
      toast.success('Default model updated');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to update default model');
    }
  };

  const handleDiscover = async (providerId: string) => {
    setDiscoveringId(providerId);
    try {
      const res = await api.discoverProviderModels(providerId);
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['settings'] }),
        queryClient.invalidateQueries({ queryKey: ['session-snapshot'] }),
      ]);
      toast.success(`Discovered ${res.models.length} model(s) on ${providerId}`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Model discovery failed');
    } finally {
      setDiscoveringId(null);
    }
  };

  const handleRemoveProvider = async () => {
    if (!removeTarget) return;
    try {
      await api.removeProvider(removeTarget.id);
      await refreshAll();
      toast.success(`Removed “${removeTarget.displayName}”`);
      setRemoveTarget(null);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not remove provider');
    }
  };

  return (
    <div className="space-y-6">
      <div className="space-y-1">
        <h2 className="text-base font-semibold tracking-tight text-foreground">Providers &amp; models</h2>
        <p className="text-xs leading-relaxed text-muted-foreground">
          Default model route for new sessions, plus every configured built-in provider and custom gateway. Each route
          appears in the per-session model picker.
        </p>
      </div>

      {/* Default route — Opensource UI SelectFieldInput */}
      <div className="grid gap-4 rounded-2xl border border-neutral-200 bg-white p-4 md:grid-cols-2">
        <SelectFieldInput
          label="Default provider"
          placeholder="Select a configured provider"
          value={settings.activeProvider}
          disabled={disabled}
          onValueChange={(val) => void handleDefaultProviderChange(val)}
          options={settings.providers.map((p) => ({
            value: p.id,
            label: `${p.displayName}${p.keyClass === 'missing' ? ' — key missing' : ''}`,
          }))}
        />

        <SelectFieldInput
          label="Default model"
          placeholder="Discover or enter model IDs"
          value={settings.activeModel}
          disabled={disabled || settings.activeModels.length === 0}
          onValueChange={(val) => void handleDefaultModelChange(val)}
          options={settings.activeModels.map((m) => ({
            value: m.id,
            label: m.name || m.id,
          }))}
        />
      </div>

      {/* Configured providers table */}
      <div className="space-y-3">
        <div className="flex items-center justify-between gap-2">
          <h3 className="text-sm font-semibold text-neutral-900">Configured providers</h3>
          <ThreeDButton
            size="sm"
            onClick={() => {
              setEditingProvider(null);
              setProviderModalOpen(true);
            }}
            disabled={disabled}
          >
            <Plus className="h-3.5 w-3.5" />
            Add provider
          </ThreeDButton>
        </div>

        <div className="overflow-x-auto rounded-xl border border-border bg-card">
          <table className="w-full text-left text-sm">
            <thead>
              <tr className="border-b border-border bg-muted/40 text-xs font-medium text-muted-foreground">
                <th className="px-3.5 py-2.5">Provider</th>
                <th className="px-3.5 py-2.5">API</th>
                <th className="px-3.5 py-2.5">Key</th>
                <th className="px-3.5 py-2.5">Models</th>
                <th className="px-3.5 py-2.5 text-right">Actions</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-border">
              {settings.providers.length === 0 ? (
                <tr>
                  <td colSpan={5} className="px-4 py-8 text-center text-sm text-muted-foreground">
                    No providers configured yet. Add one to start chatting.
                  </td>
                </tr>
              ) : (
                settings.providers.map((row) => (
                  <tr key={row.id} className="hover:bg-accent/35">
                    <td className="px-3.5 py-2.5">
                      <div className="flex items-center gap-1.5 font-medium text-foreground">
                        <span>{row.displayName}</span>
                        {row.isActive && <Badge variant="default">default</Badge>}
                        {row.isCustom && <Badge variant="outline">custom</Badge>}
                      </div>
                      <p className="mt-0.5 max-w-[260px] truncate font-mono text-[0.6875rem] text-muted-foreground" title={row.baseUrl}>
                        {row.baseUrl}
                      </p>
                    </td>
                    <td className="px-3.5 py-2.5 text-xs text-muted-foreground">{row.apiTypeLabel}</td>
                    <td className="px-3.5 py-2.5">
                      <Badge
                        variant={
                          row.keyClass === 'ok'
                            ? 'success'
                            : row.keyClass === 'missing'
                              ? 'destructive'
                              : 'secondary'
                        }
                      >
                        {row.keyStatus}
                      </Badge>
                    </td>
                    <td
                      className="px-3.5 py-2.5 text-xs tabular-nums text-muted-foreground"
                      title={row.models.map((m) => m.id).join(', ')}
                    >
                      {row.models.length} model{row.models.length === 1 ? '' : 's'}
                    </td>
                    <td className="px-3.5 py-2.5 text-right">
                      <div className="inline-flex items-center gap-1">
                        <Button
                          size="xs"
                          variant="outline"
                          disabled={disabled || discoveringId !== null}
                          onClick={() => void handleDiscover(row.id)}
                        >
                          {discoveringId === row.id ? 'Loading…' : 'Discover'}
                        </Button>
                        <Button
                          size="xs"
                          variant="outline"
                          disabled={disabled}
                          onClick={() => {
                            setEditingProvider(row);
                            setProviderModalOpen(true);
                          }}
                        >
                          Edit
                        </Button>
                        <Button
                          size="icon-sm"
                          variant="ghost"
                          disabled={disabled}
                          aria-label={`Remove ${row.displayName}`}
                          onClick={() => setRemoveTarget(row)}
                        >
                          <Trash2 className="h-3.5 w-3.5 text-muted-foreground hover:text-destructive-text" />
                        </Button>
                      </div>
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>

      {/* Add / Edit Provider Dialog */}
      <ProviderEditorDialog
        open={providerModalOpen}
        onOpenChange={setProviderModalOpen}
        editing={editingProvider}
        categories={settings.catalog.categories}
        catalog={settings.catalog.providers}
        onSaved={refreshAll}
      />

      {/* Confirm remove provider */}
      <AlertDialog open={Boolean(removeTarget)} onOpenChange={(o) => !o && setRemoveTarget(null)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Remove “{removeTarget?.displayName}”?</AlertDialogTitle>
            <AlertDialogDescription>
              Its saved API key, base URL override, and discovered model list will be cleared from settings.
              {removeTarget?.isActive &&
                ' This is currently your default provider — new sessions will need another default provider selected.'}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <HoldToDeleteButton
              key={removeTarget?.id ?? 'none'}
              size="sm"
              holdMs={700}
              label="Hold to remove"
              doneLabel="Removing…"
              onHoldComplete={() => void handleRemoveProvider()}
            />
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  );
}

function ProviderEditorDialog({
  open,
  onOpenChange,
  editing,
  categories,
  catalog,
  onSaved,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  editing: ProviderSummaryDto | null;
  categories: string[];
  catalog: CatalogProviderDto[];
  onSaved: () => Promise<void>;
}) {
  const [providerKey, setProviderKey] = useState('');
  const [customName, setCustomName] = useState('');
  const [apiType, setApiType] = useState('openai');
  const [baseUrl, setBaseUrl] = useState('');
  const [apiKey, setApiKey] = useState('');
  const [clearSavedKey, setClearSavedKey] = useState(false);
  const [apiKeyEnv, setApiKeyEnv] = useState('');
  const [modelsText, setModelsText] = useState('');
  const [listedModels, setListedModels] = useState<ModelInfoDto[]>([]);
  const [limitDrafts, setLimitDrafts] = useState<Record<string, ModelLimitDraft>>({});
  const [selectedIds, setSelectedIds] = useState<Set<string>>(new Set());
  const [modelFilter, setModelFilter] = useState('');
  const [listing, setListing] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const listCtrlRef = useRef<AbortController | null>(null);

  const isCustom = providerKey === '__custom';
  const catalogMatch = useMemo(
    () => (isCustom ? null : catalog.find((c) => c.id === providerKey) ?? null),
    [catalog, isCustom, providerKey],
  );

  const groupedCatalog = useMemo(() => {
    const order = categories.length > 0 ? categories : Array.from(new Set(catalog.map((c) => c.category)));
    return order
      .map((cat) => ({
        category: cat,
        items: catalog.filter((p) => p.category === cat),
      }))
      .filter((g) => g.items.length > 0);
  }, [categories, catalog]);

  const filteredModels = useMemo(() => {
    const q = modelFilter.trim().toLowerCase();
    if (!q) return listedModels;
    return listedModels.filter(
      (m) => m.id.toLowerCase().includes(q) || (m.name && m.name.toLowerCase().includes(q)),
    );
  }, [listedModels, modelFilter]);

  useEffect(() => {
    if (!open) {
      listCtrlRef.current?.abort();
      return;
    }
    setError(null);
    setApiKey('');
    setClearSavedKey(false);
    setModelFilter('');
    if (editing) {
      setProviderKey(editing.isCustom ? '__custom' : editing.id);
      setCustomName(editing.isCustom ? editing.id : '');
      setApiType(editing.apiType);
      setBaseUrl(editing.baseUrl);
      setApiKeyEnv(editing.apiKeyEnv ?? '');
      setListedModels(editing.models);
      setLimitDrafts(buildLimitDrafts(editing.models));
      setSelectedIds(new Set(editing.models.map((m) => m.id)));
      setModelsText(editing.models.map((m) => m.id).join(', '));
    } else {
      setProviderKey('');
      setCustomName('');
      setApiType('openai');
      setBaseUrl('');
      setApiKeyEnv('');
      setListedModels([]);
      setLimitDrafts({});
      setSelectedIds(new Set());
      setModelsText('');
    }
  }, [open, editing]);

  const handleProviderSelect = (nextKey: string) => {
    setProviderKey(nextKey);
    setError(null);
    if (nextKey === '__custom') {
      setBaseUrl('');
      setApiType('openai');
      return;
    }
    const info = catalog.find((c) => c.id === nextKey);
    if (info) {
      setBaseUrl(info.defaultBaseUrl);
      setApiType(nextKey === 'anthropic' ? 'anthropic' : 'openai');
    }
  };

  const handleListModels = async () => {
    if (!baseUrl.trim()) {
      setError('Enter a Base URL first.');
      return;
    }
    listCtrlRef.current?.abort();
    const ctrl = new AbortController();
    listCtrlRef.current = ctrl;
    setListing(true);
    setError(null);
    try {
      const res = await api.previewModels(
        {
          providerId: isCustom ? customName.trim() || 'custom' : providerKey,
          isCustom,
          baseUrl: baseUrl.trim(),
          apiKey: apiKey.trim() || undefined,
          apiKeyEnv: apiKeyEnv.trim() || undefined,
          apiType,
        },
        ctrl.signal,
      );
      // Preserve any manual per-model limit overrides already configured in this modal.
      const mergedModels = res.models.map((m) => {
        const prevDraft = limitDrafts[m.id];
        if (!prevDraft?.edited) return m;
        const prevCtx = parseOptionalLimit(prevDraft.ctx, MODEL_CTX_MIN, MODEL_CTX_MAX);
        const prevOut = parseOptionalLimit(prevDraft.out, MODEL_OUT_MIN, MODEL_OUT_MAX);
        return {
          ...m,
          contextWindowTokens: prevCtx.ok ? prevCtx.value : m.contextWindowTokens,
          maxOutputTokens: prevOut.ok ? prevOut.value : m.maxOutputTokens,
          manualLimits: true,
        };
      });
      setListedModels(mergedModels);
      setLimitDrafts((prev) => {
        const next = buildLimitDrafts(mergedModels);
        for (const m of mergedModels) {
          if (prev[m.id]?.edited) next[m.id] = prev[m.id];
        }
        return next;
      });
      const ids = mergedModels.map((m) => m.id);
      setSelectedIds(new Set(ids));
      setModelsText(ids.join(', '));
      toast.success(`Found ${res.count} model(s)`);
    } catch (err) {
      if ((err as Error).name !== 'AbortError') {
        setError(err instanceof Error ? err.message : 'Could not fetch models.');
      }
    } finally {
      setListing(false);
    }
  };

  const syncModelsText = (next: Set<string>) => {
    setSelectedIds(next);
    setModelsText(Array.from(next).join(', '));
  };

  const syncTypedModelsToList = () => {
    const typedIds = modelsText
      .split(/[,\n;]+/)
      .map((s) => s.trim())
      .filter(Boolean);
    if (typedIds.length === 0) return;
    const existing = new Set(listedModels.map((m) => m.id));
    const added = typedIds.filter((id) => !existing.has(id));
    if (added.length > 0) {
      setListedModels((prev) => [
        ...prev,
        ...added.map((id) => ({ id, name: id, reasoningEfforts: [] })),
      ]);
      setLimitDrafts((prev) => {
        const next = { ...prev };
        for (const id of added) {
          if (!next[id]) next[id] = { ctx: '', out: '', edited: false };
        }
        return next;
      });
    }
    setSelectedIds((prev) => {
      const next = new Set(prev);
      for (const id of typedIds) next.add(id);
      return next;
    });
  };

  const updateModelLimitDraft = (modelId: string, field: 'ctx' | 'out', value: string) => {
    setLimitDrafts((prev) => {
      const existing = prev[modelId] ?? { ctx: '', out: '', edited: false };
      return {
        ...prev,
        [modelId]: {
          ...existing,
          [field]: value,
          edited: true,
        },
      };
    });
  };

  const selectFiltered = () => {
    const next = new Set(selectedIds);
    for (const m of filteredModels) next.add(m.id);
    syncModelsText(next);
  };

  const clearFiltered = () => {
    const next = new Set(selectedIds);
    for (const m of filteredModels) next.delete(m.id);
    syncModelsText(next);
  };

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    const typedIds = modelsText
      .split(/[,\n;]+/)
      .map((s) => s.trim())
      .filter(Boolean);
    const mergedIds = Array.from(new Set([...selectedIds, ...typedIds]));
    const sizeById = new Map(listedModels.map((m) => [m.id, m]));

    const resolvedModels: {
      id: string;
      contextWindowTokens?: number | null;
      maxOutputTokens?: number | null;
      manualLimits?: boolean;
    }[] = [];

    for (const id of mergedIds) {
      const meta = sizeById.get(id);
      const draft = limitDrafts[id];
      if (draft?.edited) {
        const ctxParsed = parseOptionalLimit(draft.ctx, MODEL_CTX_MIN, MODEL_CTX_MAX);
        if (!ctxParsed.ok) {
          setError(`Invalid context window "${draft.ctx}" for ${id}. Use a number or shorthand like 500K or 1M, or leave blank.`);
          return;
        }
        const outParsed = parseOptionalLimit(draft.out, MODEL_OUT_MIN, MODEL_OUT_MAX);
        if (!outParsed.ok) {
          setError(`Invalid max output "${draft.out}" for ${id}. Use a number or shorthand like 64K or 256K, or leave blank.`);
          return;
        }
        resolvedModels.push({
          id,
          contextWindowTokens: ctxParsed.value,
          maxOutputTokens: outParsed.value,
          manualLimits: true,
        });
      } else {
        resolvedModels.push({
          id,
          contextWindowTokens: meta?.contextWindowTokens ?? null,
          maxOutputTokens: meta?.maxOutputTokens ?? null,
          manualLimits: Boolean(meta?.manualLimits),
        });
      }
    }

    setSaving(true);
    setError(null);
    try {
      await api.saveProvider({
        isCustom,
        originalName: editing?.isCustom ? editing.id : undefined,
        id: isCustom ? customName.trim() : providerKey,
        baseUrl: baseUrl.trim(),
        apiType,
        apiKey: clearSavedKey ? undefined : apiKey.trim().length > 0 ? apiKey.trim() : editing ? null : '',
        clearApiKey: clearSavedKey || undefined,
        apiKeyEnv: isCustom ? apiKeyEnv.trim() || null : undefined,
        models: resolvedModels,
      });
      await onSaved();
      toast.success('Provider saved');
      onOpenChange(false);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to save provider.');
    } finally {
      setSaving(false);
    }
  };

  const defaultUrl = catalogMatch?.defaultBaseUrl ?? editing?.defaultBaseUrl ?? null;
  const showResetUrl = Boolean(defaultUrl && baseUrl.trim().replace(/\/+$/, '') !== defaultUrl.replace(/\/+$/, ''));

  const providerOptions = useMemo<SelectFieldOption[]>(() => {
    const opts: SelectFieldOption[] = [];
    for (const grp of groupedCatalog) {
      const groupLabel = formatCategoryLabel(grp.category);
      for (const p of grp.items) {
        opts.push({ value: p.id, label: p.name, group: groupLabel });
      }
    }
    opts.push({ value: '__custom', label: 'Custom gateway…', group: 'Custom' });
    return opts;
  }, [groupedCatalog]);

  const apiProtocolOptions: readonly SelectFieldOption[] = [
    { value: 'openai', label: 'OpenAI-compatible (auto)' },
    { value: 'responses', label: 'OpenAI Responses' },
    { value: 'anthropic', label: 'Anthropic Messages' },
  ];

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent
        className="flex max-h-[calc(100dvh-2rem)] max-w-2xl flex-col gap-0 overflow-hidden p-0"
        onPointerDownOutside={(e) => e.preventDefault()}
      >
        <DialogHeader className="shrink-0 border-b border-border/70 px-5 pt-4 pb-3">
          <DialogTitle>{editing ? `Edit ${editing.displayName}` : 'Add provider'}</DialogTitle>
          <DialogDescription>
            {editing?.hasSavedKey
              ? `Saved key (${editing.keyHint}) is kept unless you enter a new key or clear it.`
              : 'Configure an endpoint, API key, and model IDs.'}
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSave} className="flex min-h-0 flex-1 flex-col overflow-hidden">
          <div className="min-h-0 flex-1 space-y-3.5 overflow-y-auto px-5 py-4">
          <div className="grid gap-3 md:grid-cols-2">
            <SelectFieldInput
              label="Provider"
              placeholder="Select provider…"
              value={providerKey}
              disabled={Boolean(editing)}
              onValueChange={handleProviderSelect}
              options={providerOptions}
            />

            <SelectFieldInput
              label="API protocol"
              value={apiType}
              onValueChange={setApiType}
              options={apiProtocolOptions}
            />

            {isCustom && (
              <>
                <label className="flex flex-col gap-1.5">
                  <span className="text-xs font-medium text-foreground">Gateway name</span>
                  <Input value={customName} onChange={(e) => setCustomName(e.target.value)} placeholder="my-gateway" />
                </label>

                <label className="flex flex-col gap-1.5">
                  <span className="text-xs font-medium text-foreground">API key env var (optional)</span>
                  <Input
                    value={apiKeyEnv}
                    onChange={(e) => setApiKeyEnv(e.target.value)}
                    placeholder="MY_GATEWAY_API_KEY"
                    className="font-mono text-xs"
                  />
                </label>
              </>
            )}

            <div className="space-y-1.5 md:col-span-2">
              <div className="flex items-center justify-between gap-2">
                <label htmlFor="provider-base-url" className="text-xs font-medium text-foreground">
                  Base URL
                </label>
                {showResetUrl && defaultUrl && (
                  <button
                    type="button"
                    onClick={() => setBaseUrl(defaultUrl)}
                    className="inline-flex items-center gap-1 text-[0.6875rem] font-medium text-primary-text hover:underline cursor-pointer"
                  >
                    <RotateCcw className="h-3 w-3" />
                    Reset to {defaultUrl}
                  </button>
                )}
              </div>
              <Input
                id="provider-base-url"
                value={baseUrl}
                onChange={(e) => setBaseUrl(e.target.value)}
                placeholder="https://api.openai.com/v1"
                className="font-mono text-xs"
              />
            </div>

            <div className="space-y-1.5 md:col-span-2">
              <div className="flex items-center justify-between gap-2">
                <label htmlFor="provider-api-key" className="text-xs font-medium text-foreground">
                  API key{' '}
                  {catalogMatch && !catalogMatch.requiresApiKey
                    ? '(optional)'
                    : editing?.hasSavedKey
                      ? '(leave blank to keep saved key)'
                      : ''}
                </label>
                {editing?.hasSavedKey && (
                  <label className="flex items-center gap-1.5 text-[0.6875rem] text-muted-foreground cursor-pointer">
                    <Checkbox
                      checked={clearSavedKey}
                      onCheckedChange={(v) => {
                        setClearSavedKey(v === true);
                        if (v === true) setApiKey('');
                      }}
                    />
                    <span>Clear saved key</span>
                  </label>
                )}
              </div>
              <PasswordFieldInput
                id="provider-api-key"
                value={apiKey}
                disabled={clearSavedKey}
                onChange={(e) => setApiKey(e.target.value)}
                placeholder={editing?.hasSavedKey ? editing.keyHint : 'sk-…'}
                showLabel="Show API key"
                hideLabel="Hide API key"
                autoComplete="off"
              />
              {!isCustom && (catalogMatch?.apiKeyEnv || editing?.apiKeyEnv) && (
                <p className="text-[0.6875rem] text-muted-foreground">
                  Or set environment variable{' '}
                  <code className="font-mono text-foreground">{catalogMatch?.apiKeyEnv ?? editing?.apiKeyEnv}</code>
                </p>
              )}
            </div>
          </div>

          <div className="space-y-2">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <span className="text-xs font-medium text-foreground">
                Models{' '}
                {listedModels.length > 0 && (
                  <span className="font-normal tabular-nums text-muted-foreground">
                    ({selectedIds.size} of {listedModels.length} selected)
                  </span>
                )}
              </span>
              <div className="flex items-center gap-1.5">
                {listing && (
                  <Button
                    size="xs"
                    variant="ghost"
                    type="button"
                    onClick={() => listCtrlRef.current?.abort()}
                  >
                    <X className="h-3 w-3" />
                    Cancel
                  </Button>
                )}
                <Button size="xs" variant="outline" type="button" disabled={listing} onClick={() => void handleListModels()}>
                  {listing && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
                  {listing ? 'Fetching…' : 'List models from API'}
                </Button>
                {listedModels.length > 0 && (
                  <>
                    <Button size="xs" variant="ghost" type="button" onClick={selectFiltered}>
                      {modelFilter.trim() ? 'Select filtered' : 'Select all'}
                    </Button>
                    <Button
                      size="xs"
                      variant="ghost"
                      type="button"
                      disabled={selectedIds.size === 0}
                      onClick={clearFiltered}
                    >
                      Clear
                    </Button>
                  </>
                )}
              </div>
            </div>

            {listedModels.length > 0 && (
              <div className="space-y-1.5">
                {listedModels.length > 6 && (
                  <SearchInput
                    compact
                    value={modelFilter}
                    onChange={(val) => setModelFilter(val)}
                    onClear={() => setModelFilter('')}
                    placeholder="Filter listed models…"
                    label="Filter listed models"
                  />
                )}

                <div className="overflow-hidden rounded-lg border border-border bg-background">
                  <div className="grid grid-cols-[minmax(0,1fr)_5.25rem_5.25rem] items-center gap-2 border-b border-border/70 bg-muted/40 px-2.5 py-1 font-mono text-[0.625rem] font-medium tracking-wider text-muted-foreground uppercase">
                    <span>Model</span>
                    <span className="text-right">Context</span>
                    <span className="text-right">Max out</span>
                  </div>
                  <div className="max-h-40 space-y-0.5 overflow-y-auto p-1.5">
                    {filteredModels.length === 0 ? (
                      <p className="py-3 text-center text-xs text-muted-foreground">
                        No models match “{modelFilter}”.
                      </p>
                    ) : (
                      filteredModels.map((m) => {
                        const draft = limitDrafts[m.id] ?? {
                          ctx: formatTokenInput(m.contextWindowTokens),
                          out: formatTokenInput(m.maxOutputTokens),
                          edited: Boolean(m.manualLimits),
                        };
                        const ctxInvalid =
                          draft.ctx.trim() !== '' && !parseOptionalLimit(draft.ctx, MODEL_CTX_MIN, MODEL_CTX_MAX).ok;
                        const outInvalid =
                          draft.out.trim() !== '' && !parseOptionalLimit(draft.out, MODEL_OUT_MIN, MODEL_OUT_MAX).ok;
                        return (
                          <div
                            key={m.id}
                            className="grid grid-cols-[minmax(0,1fr)_5.25rem_5.25rem] items-center gap-2 rounded px-1 py-1 text-xs hover:bg-accent/40"
                          >
                            <label className="flex min-w-0 cursor-pointer items-center gap-2">
                              <Checkbox
                                checked={selectedIds.has(m.id)}
                                onCheckedChange={(v) => {
                                  const next = new Set(selectedIds);
                                  if (v === true) next.add(m.id);
                                  else next.delete(m.id);
                                  syncModelsText(next);
                                }}
                              />
                              <span className="truncate font-mono" title={m.id}>
                                {m.id}
                              </span>
                            </label>
                            <input
                              type="text"
                              inputMode="numeric"
                              spellCheck={false}
                              aria-label={`Context window for ${m.id}`}
                              title={
                                draft.edited
                                  ? 'Custom context window override (preserved on Discover; clear to use global setting)'
                                  : 'Context window (e.g. 500K, 1M; leave blank to use global setting)'
                              }
                              placeholder="auto"
                              value={draft.ctx}
                              aria-invalid={ctxInvalid || undefined}
                              onChange={(e) => updateModelLimitDraft(m.id, 'ctx', e.target.value)}
                              className={cn(
                                'h-6 w-full rounded border bg-card px-1.5 text-right font-mono text-[0.6875rem] tabular-nums text-foreground outline-none transition-colors placeholder:text-muted-foreground/60 focus:border-primary',
                                ctxInvalid
                                  ? 'border-destructive'
                                  : draft.edited
                                    ? 'border-primary/45'
                                    : 'border-border',
                              )}
                            />
                            <input
                              type="text"
                              inputMode="numeric"
                              spellCheck={false}
                              aria-label={`Max output tokens for ${m.id}`}
                              title={
                                draft.edited
                                  ? 'Custom max output override (preserved on Discover; clear to use global setting)'
                                  : 'Max output tokens (e.g. 64K, 256K; leave blank to use global setting)'
                              }
                              placeholder="auto"
                              value={draft.out}
                              aria-invalid={outInvalid || undefined}
                              onChange={(e) => updateModelLimitDraft(m.id, 'out', e.target.value)}
                              className={cn(
                                'h-6 w-full rounded border bg-card px-1.5 text-right font-mono text-[0.6875rem] tabular-nums text-foreground outline-none transition-colors placeholder:text-muted-foreground/60 focus:border-primary',
                                outInvalid
                                  ? 'border-destructive'
                                  : draft.edited
                                    ? 'border-primary/45'
                                    : 'border-border',
                              )}
                            />
                          </div>
                        );
                      })
                    )}
                  </div>
                </div>
                <p className="text-[0.6875rem] text-muted-foreground">
                  Edit Context or Max out (e.g. <code className="font-mono">1M</code>, <code className="font-mono">500K</code>) to override gateway-reported limits, or clear a field to follow Settings. Manual overrides are preserved on Discover.
                </p>
              </div>
            )}

            <Textarea
              rows={2}
              value={modelsText}
              onChange={(e) => setModelsText(e.target.value)}
              onBlur={syncTypedModelsToList}
              placeholder="Comma-separated model IDs (e.g. gpt-5.4, claude-sonnet-4-6)"
              className="font-mono text-xs"
            />
          </div>

          {error && (
            <div role="alert" className="rounded-lg border border-destructive/30 bg-destructive/10 px-3 py-2 text-xs text-destructive-text">
              {error}
            </div>
          )}
          </div>

          <DialogFooter className="shrink-0 border-t border-border/70 px-5 py-3">
            <Button variant="outline" type="button" onClick={() => onOpenChange(false)} disabled={saving}>
              Cancel
            </Button>
            <ThreeDButton type="submit" size="sm" disabled={saving || !providerKey}>
              {saving ? 'Saving…' : 'Save provider'}
            </ThreeDButton>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
