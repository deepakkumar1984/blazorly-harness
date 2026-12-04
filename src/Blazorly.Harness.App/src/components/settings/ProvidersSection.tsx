import { useEffect, useMemo, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Loader2, Plus, RotateCcw, Search, Trash2, X } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { CatalogProviderDto, ModelInfoDto, ProviderSummaryDto, SettingsSnapshot } from '@/api/types';
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from '@/components/ui/alert-dialog';
import { Badge } from '@/components/ui/badge';
import { Button, buttonVariants } from '@/components/ui/button';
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
import { formatTokens } from '@/lib/utils';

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
      await queryClient.invalidateQueries({ queryKey: ['settings'] });
      toast.success('Default model updated');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to update default model');
    }
  };

  const handleDiscover = async (providerId: string) => {
    setDiscoveringId(providerId);
    try {
      const res = await api.discoverProviderModels(providerId);
      await queryClient.invalidateQueries({ queryKey: ['settings'] });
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

      {/* Default route */}
      <div className="grid gap-4 rounded-xl border border-border bg-card p-4 sm:grid-cols-2">
        <label className="flex flex-col gap-1.5">
          <span className="text-xs font-medium text-foreground">Default provider</span>
          <select
            value={settings.activeProvider}
            onChange={(e) => void handleDefaultProviderChange(e.target.value)}
            disabled={disabled}
            className="flex h-9 w-full rounded-md border border-input bg-background px-3 text-sm text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
          >
            <option value="">Select a configured provider</option>
            {settings.providers.map((p) => (
              <option key={p.id} value={p.id}>
                {p.displayName}
                {p.keyClass === 'missing' ? ' — key missing' : ''}
              </option>
            ))}
          </select>
        </label>

        <label className="flex flex-col gap-1.5">
          <span className="text-xs font-medium text-foreground">Default model</span>
          <select
            value={settings.activeModel}
            onChange={(e) => void handleDefaultModelChange(e.target.value)}
            disabled={disabled || settings.activeModels.length === 0}
            className="flex h-9 w-full rounded-md border border-input bg-background px-3 text-sm text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
          >
            {settings.activeModels.length === 0 && <option value="">Discover or enter model IDs</option>}
            {settings.activeModels.map((m) => (
              <option key={m.id} value={m.id}>
                {m.name || m.id}
              </option>
            ))}
          </select>
        </label>
      </div>

      {/* Configured providers table */}
      <div className="space-y-3">
        <div className="flex items-center justify-between gap-2">
          <h3 className="text-sm font-semibold text-foreground">Configured providers</h3>
          <Button
            size="sm"
            onClick={() => {
              setEditingProvider(null);
              setProviderModalOpen(true);
            }}
            disabled={disabled}
          >
            <Plus className="h-4 w-4" />
            Add provider
          </Button>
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
                      <p className="mt-0.5 max-w-[260px] truncate font-mono text-[11px] text-muted-foreground" title={row.baseUrl}>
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
            <AlertDialogAction
              onClick={() => void handleRemoveProvider()}
              className={buttonVariants({ variant: 'destructive' })}
            >
              Remove provider
            </AlertDialogAction>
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
      setSelectedIds(new Set(editing.models.map((m) => m.id)));
      setModelsText(editing.models.map((m) => m.id).join(', '));
    } else {
      setProviderKey('');
      setCustomName('');
      setApiType('openai');
      setBaseUrl('');
      setApiKeyEnv('');
      setListedModels([]);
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
      setListedModels(res.models);
      const ids = res.models.map((m) => m.id);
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
        models: mergedIds.map((id) => {
          const meta = sizeById.get(id);
          return {
            id,
            contextWindowTokens: meta?.contextWindowTokens ?? null,
            maxOutputTokens: meta?.maxOutputTokens ?? null,
          };
        }),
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

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-2xl" onPointerDownOutside={(e) => e.preventDefault()}>
        <DialogHeader>
          <DialogTitle>{editing ? `Edit ${editing.displayName}` : 'Add provider'}</DialogTitle>
          <DialogDescription>
            {editing?.hasSavedKey
              ? `Saved key (${editing.keyHint}) is kept unless you enter a new key or clear it.`
              : 'Configure an endpoint, API key, and model IDs.'}
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSave} className="space-y-4">
          <div className="grid gap-3 sm:grid-cols-2">
            <label className="flex flex-col gap-1.5">
              <span className="text-xs font-medium text-foreground">Provider</span>
              <select
                value={providerKey}
                disabled={Boolean(editing)}
                onChange={(e) => handleProviderSelect(e.target.value)}
                className="flex h-9 w-full rounded-md border border-input bg-card px-3 text-sm text-foreground disabled:opacity-60"
              >
                <option value="">Select provider…</option>
                {groupedCatalog.map((grp) => (
                  <optgroup key={grp.category} label={formatCategoryLabel(grp.category)}>
                    {grp.items.map((p) => (
                      <option key={p.id} value={p.id}>
                        {p.name}
                      </option>
                    ))}
                  </optgroup>
                ))}
                <option value="__custom">Custom gateway…</option>
              </select>
            </label>

            <label className="flex flex-col gap-1.5">
              <span className="text-xs font-medium text-foreground">API protocol</span>
              <select
                value={apiType}
                onChange={(e) => setApiType(e.target.value)}
                className="flex h-9 w-full rounded-md border border-input bg-card px-3 text-sm text-foreground"
              >
                <option value="openai">OpenAI-compatible (auto)</option>
                <option value="responses">OpenAI Responses</option>
                <option value="anthropic">Anthropic Messages</option>
              </select>
            </label>

            {isCustom && (
              <label className="flex flex-col gap-1.5 sm:col-span-2">
                <span className="text-xs font-medium text-foreground">Gateway name</span>
                <Input value={customName} onChange={(e) => setCustomName(e.target.value)} placeholder="my-gateway" />
              </label>
            )}

            <div className="space-y-1.5 sm:col-span-2">
              <div className="flex items-center justify-between gap-2">
                <label htmlFor="provider-base-url" className="text-xs font-medium text-foreground">
                  Base URL
                </label>
                {showResetUrl && defaultUrl && (
                  <button
                    type="button"
                    onClick={() => setBaseUrl(defaultUrl)}
                    className="inline-flex items-center gap-1 text-[11px] font-medium text-primary-text hover:underline cursor-pointer"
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

            <div className="space-y-1.5 sm:col-span-2">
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
                  <label className="flex items-center gap-1.5 text-[11px] text-muted-foreground cursor-pointer">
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
              <Input
                id="provider-api-key"
                type="password"
                value={apiKey}
                disabled={clearSavedKey}
                onChange={(e) => setApiKey(e.target.value)}
                placeholder={editing?.hasSavedKey ? editing.keyHint : 'sk-…'}
                autoComplete="off"
              />
              {!isCustom && (catalogMatch?.apiKeyEnv || editing?.apiKeyEnv) && (
                <p className="text-[11px] text-muted-foreground">
                  Or set environment variable{' '}
                  <code className="font-mono text-foreground">{catalogMatch?.apiKeyEnv ?? editing?.apiKeyEnv}</code>
                </p>
              )}
            </div>

            {isCustom && (
              <label className="flex flex-col gap-1.5 sm:col-span-2">
                <span className="text-xs font-medium text-foreground">API key environment variable (optional)</span>
                <Input
                  value={apiKeyEnv}
                  onChange={(e) => setApiKeyEnv(e.target.value)}
                  placeholder="MY_GATEWAY_API_KEY"
                  className="font-mono text-xs"
                />
              </label>
            )}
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
                  <div className="relative">
                    <Search className="pointer-events-none absolute left-2.5 top-1/2 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
                    <Input
                      value={modelFilter}
                      onChange={(e) => setModelFilter(e.target.value)}
                      placeholder="Filter listed models…"
                      className="h-7 pl-8 text-xs"
                    />
                  </div>
                )}

                <div className="max-h-36 space-y-0.5 overflow-y-auto rounded-lg border border-border bg-background p-1.5">
                  {filteredModels.length === 0 ? (
                    <p className="py-3 text-center text-xs text-muted-foreground">
                      No models match “{modelFilter}”.
                    </p>
                  ) : (
                    filteredModels.map((m) => (
                      <label
                        key={m.id}
                        className="flex items-center justify-between gap-2 rounded px-1.5 py-1 text-xs hover:bg-accent/50 cursor-pointer"
                      >
                        <span className="flex min-w-0 items-center gap-2">
                          <Checkbox
                            checked={selectedIds.has(m.id)}
                            onCheckedChange={(v) => {
                              const next = new Set(selectedIds);
                              if (v === true) next.add(m.id);
                              else next.delete(m.id);
                              syncModelsText(next);
                            }}
                          />
                          <span className="truncate font-mono">{m.id}</span>
                        </span>
                        {m.contextWindowTokens && (
                          <span className="shrink-0 font-mono text-[11px] tabular-nums text-muted-foreground">
                            {formatTokens(m.contextWindowTokens)}
                          </span>
                        )}
                      </label>
                    ))
                  )}
                </div>
              </div>
            )}

            <Textarea
              rows={2}
              value={modelsText}
              onChange={(e) => setModelsText(e.target.value)}
              placeholder="Comma-separated model IDs (e.g. gpt-5.4, claude-sonnet-4-6)"
              className="font-mono text-xs"
            />
          </div>

          {error && (
            <div role="alert" className="rounded-lg border border-destructive/30 bg-destructive/10 px-3 py-2 text-xs text-destructive-text">
              {error}
            </div>
          )}

          <DialogFooter>
            <Button variant="outline" type="button" onClick={() => onOpenChange(false)} disabled={saving}>
              Cancel
            </Button>
            <Button type="submit" disabled={saving || !providerKey}>
              {saving ? 'Saving…' : 'Save provider'}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
