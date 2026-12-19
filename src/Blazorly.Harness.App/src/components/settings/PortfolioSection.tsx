import { useEffect, useMemo, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { CircleDollarSign, Plus, RefreshCw, Route, Trash2, TriangleAlert } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { SettingsSnapshot } from '@/api/types';
import { Button } from '@/components/ui/button';
import { cn } from '@/lib/utils';

interface PriceDraft {
  provider: string;
  model: string;
  input: string;
  output: string;
  cacheRead: string;
  cacheWrite: string;
}

type RoleDraft = { provider: string; model: string };

export function PortfolioSection({ settings }: { settings: SettingsSnapshot }) {
  const queryClient = useQueryClient();
  const { data: portfolio, isLoading, refetch } = useQuery({
    queryKey: ['portfolio'],
    queryFn: () => api.getPortfolio(),
  });

  const [enabled, setEnabled] = useState(false);
  const [roles, setRoles] = useState<Record<string, RoleDraft>>({});
  const [prices, setPrices] = useState<PriceDraft[]>([]);
  const [dirty, setDirty] = useState(false);
  const [saving, setSaving] = useState(false);

  useEffect(() => {
    if (!portfolio || dirty) return;
    setEnabled(portfolio.enabled);
    setRoles(
      Object.fromEntries(
        Object.entries(portfolio.roles ?? {}).map(([role, route]) => [
          role,
          { provider: route.provider ?? '', model: route.model ?? '' },
        ]),
      ),
    );
    setPrices(
      (portfolio.pricing ?? []).map((price) => ({
        provider: price.provider,
        model: price.model,
        input: String(price.inputUsdPerMillion),
        output: String(price.outputUsdPerMillion),
        cacheRead: price.cacheReadUsdPerMillion != null ? String(price.cacheReadUsdPerMillion) : '',
        cacheWrite: price.cacheWriteUsdPerMillion != null ? String(price.cacheWriteUsdPerMillion) : '',
      })),
    );
  }, [portfolio, dirty]);

  const providerNames = useMemo(
    () => settings.providers.map((provider) => provider.id).sort((a, b) => a.localeCompare(b)),
    [settings.providers],
  );

  const updateRole = (roleId: string, patch: Partial<RoleDraft>) => {
    setDirty(true);
    setRoles((current) => ({ ...current, [roleId]: { ...(current[roleId] ?? { provider: '', model: '' }), ...patch } }));
  };

  const updatePrice = (index: number, patch: Partial<PriceDraft>) => {
    setDirty(true);
    setPrices((current) => current.map((row, i) => (i === index ? { ...row, ...patch } : row)));
  };

  const save = async () => {
    const cleanRoles: Record<string, { provider: string; model: string }> = {};
    for (const [role, route] of Object.entries(roles)) {
      const provider = route.provider.trim();
      const model = route.model.trim();
      if (!provider && !model) continue;
      if (!provider || !model) {
        toast.error(`Choose both a provider and model for the ${role} role, or leave both blank.`);
        return;
      }
      cleanRoles[role] = { provider, model };
    }
    const cleanPrices = [];
    for (const row of prices) {
      if (!row.provider.trim() && !row.model.trim()) continue;
      if (!row.provider.trim() || !row.model.trim()) {
        toast.error('Each price row needs both a provider and a model.');
        return;
      }
      const nums = [row.input, row.output, row.cacheRead, row.cacheWrite]
        .filter((v) => v.trim() !== '')
        .map(Number);
      if (nums.some((v) => !Number.isFinite(v) || v < 0) || !row.input.trim() || !row.output.trim()) {
        toast.error('Enter valid non-negative input and output prices for each model.');
        return;
      }
      const cacheRead = row.cacheRead.trim() === '' ? null : Number(row.cacheRead);
      const cacheWrite = row.cacheWrite.trim() === '' ? null : Number(row.cacheWrite);
      const inputVal = Number(row.input);
      const outputVal = Number(row.output);
      cleanPrices.push({
        provider: row.provider.trim(),
        model: row.model.trim(),
        inputUsdPerMillion: inputVal,
        outputUsdPerMillion: outputVal,
        cacheReadUsdPerMillion: cacheRead,
        cacheWriteUsdPerMillion: cacheWrite,
      });
    }
    setSaving(true);
    try {
      const saved = await api.updatePortfolio({ enabled, roles: cleanRoles, pricing: cleanPrices });
      queryClient.setQueryData(['portfolio'], saved);
      toast.success('Portfolio and pricing saved');
      setDirty(false);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not save the portfolio');
    } finally {
      setSaving(false);
    }
  };

  if (isLoading && !portfolio) {
    return <p className="text-sm text-neutral-500">Loading portfolio and cost data…</p>;
  }
  if (!portfolio) {
    return (
      <div className="space-y-3 text-sm text-neutral-600">
        <p>Could not load the portfolio snapshot.</p>
        <Button size="sm" variant="outline" onClick={() => void refetch()}><RefreshCw className="h-3.5 w-3.5" /> Retry</Button>
      </div>
    );
  }

  return (
    <div className="space-y-5">
      <div>
        <h2 className="font-serif text-2xl text-neutral-900">Portfolio &amp; cost</h2>
        <p className="mt-1 max-w-3xl text-sm leading-relaxed text-neutral-500">
          Route a few named roles to different models, add the list prices you pay, and see cost per change that a Change Receipt actually proves. Everything here is computed from local session logs — no usage or pricing data leaves this machine.
        </p>
      </div>

      <div className="grid gap-3 sm:grid-cols-3">
        <SummaryCard label="Verified changes" value={String(portfolio.verifiedChanges)} detail={`${portfolio.sessionsScanned} sessions scanned`} />
        <SummaryCard
          label="Cost per verified change"
          value={portfolio.costPerVerifiedChangeUsd == null ? 'Not yet priced' : formatUsd(portfolio.costPerVerifiedChangeUsd)}
          detail={portfolio.verifiedChanges === 0 ? 'No receipt has been fully proven yet' : portfolio.costComplete ? 'All used models are priced' : 'Some used models are missing prices'}
        />
        <SummaryCard
          label="Known verified-change cost"
          value={formatUsd(portfolio.knownVerifiedCostUsd ?? 0)}
          detail={portfolio.costComplete ? 'Complete across used models' : 'Lower bound until all models are priced'}
        />
      </div>

      {portfolio.unpricedModels.length > 0 && (
        <div className="flex items-start gap-2 rounded-xl border border-amber-200 bg-amber-50 p-3 text-xs text-amber-800">
          <TriangleAlert className="mt-0.5 h-4 w-4 shrink-0" />
          <span>
            Cost is incomplete because these models have no price: <strong>{portfolio.unpricedModels.join(', ')}</strong>. Add a price row below (zero is allowed for local/free models). Unknown cost is never reported as $0.
          </span>
        </div>
      )}

      <section className="rounded-2xl border border-neutral-200 bg-white p-5 shadow-sm">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div className="flex items-start gap-2">
            <Route className="mt-0.5 h-4 w-4 text-neutral-600" />
            <div>
              <h3 className="text-sm font-semibold text-neutral-900">Role routing</h3>
              <p className="mt-0.5 max-w-2xl text-xs leading-relaxed text-neutral-500">
                Only applies where there is no explicit model choice. Off: every role inherits the chat&apos;s model. On: routed roles use the model below.
              </p>
            </div>
          </div>
          <label className="flex cursor-pointer items-center gap-2 text-xs font-medium text-neutral-700">
            <input
              type="checkbox"
              checked={enabled}
              onChange={(e) => { setEnabled(e.target.checked); setDirty(true); }}
              className="h-4 w-4 accent-neutral-900"
            />
            Enable portfolio routing
          </label>
        </div>

        <div className={cn('mt-4 space-y-2', !enabled && 'opacity-60')}>
          {portfolio.roleDefinitions.map((definition) => {
            const role = roles[definition.id] ?? { provider: '', model: '' };
            const models = settings.providers.find((p) => p.id === role.provider)?.models ?? [];
            const listId = `portfolio-models-${definition.id}`;
            return (
              <div key={definition.id} className="grid gap-3 rounded-xl border border-neutral-200 bg-neutral-50/50 p-3 md:grid-cols-[1fr_11rem_1fr]">
                <div>
                  <p className="text-xs font-semibold text-neutral-800">{definition.label}</p>
                  <p className="mt-0.5 text-[0.6875rem] leading-relaxed text-neutral-500">{definition.description}</p>
                </div>
                <select
                  aria-label={`${definition.label} provider`}
                  value={role.provider}
                  disabled={!enabled}
                  onChange={(e) => updateRole(definition.id, { provider: e.target.value, model: '' })}
                  className="h-8 rounded-lg border border-neutral-300 bg-white px-2 text-xs text-neutral-800 outline-none focus:border-neutral-500"
                >
                  <option value="">Inherit chat model</option>
                  {providerNames.map((provider) => <option key={provider} value={provider}>{provider}</option>)}
                </select>
                <div>
                  <input
                    aria-label={`${definition.label} model`}
                    list={listId}
                    value={role.model}
                    disabled={!enabled || !role.provider}
                    onChange={(e) => updateRole(definition.id, { model: e.target.value })}
                    placeholder={role.provider ? 'model id' : 'Choose a provider first'}
                    className="h-8 w-full rounded-lg border border-neutral-300 bg-white px-2 text-xs text-neutral-800 outline-none focus:border-neutral-500"
                  />
                  <datalist id={listId}>
                    {models.map((model) => <option key={model.id} value={model.id} />)}
                  </datalist>
                </div>
              </div>
            );
          })}
        </div>
      </section>

      <section className="rounded-2xl border border-neutral-200 bg-white p-5 shadow-sm">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h3 className="text-sm font-semibold text-neutral-900">Model prices (USD per million tokens)</h3>
            <p className="mt-0.5 max-w-2xl text-xs leading-relaxed text-neutral-500">
              Enter what your provider charges. Cache prices default to the input price if left blank. These are local estimates, not a bill.
            </p>
          </div>
          <Button
            size="sm"
            variant="outline"
            onClick={() => {
              setDirty(true);
              setPrices((current) => [...current, { provider: '', model: '', input: '', output: '', cacheRead: '', cacheWrite: '' }]);
            }}
          >
            <Plus className="h-3.5 w-3.5" /> Add model price
          </Button>
        </div>
        {prices.length === 0 ? (
          <div className="mt-4 rounded-xl border border-dashed border-neutral-300 p-4 text-xs text-neutral-500">
            No prices configured yet. Cost stays unknown (not $0) until you add a row for every model your sessions use.
          </div>
        ) : (
          <div className="mt-4 overflow-x-auto">
            <table className="w-full min-w-[44rem] text-left text-xs">
              <thead className="text-[0.6875rem] text-neutral-500">
                <tr>
                  <th className="pb-2 pr-2 font-medium">Provider</th>
                  <th className="pb-2 pr-2 font-medium">Model</th>
                  <th className="pb-2 pr-2 font-medium">Input $/M</th>
                  <th className="pb-2 pr-2 font-medium">Output $/M</th>
                  <th className="pb-2 pr-2 font-medium">Cache read $/M</th>
                  <th className="pb-2 pr-2 font-medium">Cache write $/M</th>
                  <th className="pb-2" />
                </tr>
              </thead>
              <tbody>
                {prices.map((row, index) => (
                  <tr key={index} className="border-t border-neutral-100">
                    {([
                      ['provider', 'provider id', 'text'],
                      ['model', 'model id', 'text'],
                      ['input', '0.27', 'number'],
                      ['output', '1.10', 'number'],
                      ['cacheRead', 'optional', 'number'],
                      ['cacheWrite', 'optional', 'number'],
                    ] as [keyof PriceDraft, string, string][]).map(([field, placeholder, type]) => (
                      <td key={field} className="py-1.5 pr-2">
                        <input
                          aria-label={`Price ${field}`}
                          type={type}
                          min={type === 'number' ? 0 : undefined}
                          step={type === 'number' ? 'any' : undefined}
                          value={row[field]}
                          onChange={(e) => updatePrice(index, { [field]: e.target.value })}
                          placeholder={placeholder}
                          className="h-7 w-full min-w-20 rounded-md border border-neutral-300 bg-white px-2 text-xs text-neutral-800 outline-none focus:border-neutral-500"
                        />
                      </td>
                    ))}
                    <td className="py-1.5 text-right">
                      <button
                        type="button"
                        aria-label="Remove model price"
                        onClick={() => { setDirty(true); setPrices((current) => current.filter((_, i) => i !== index)); }}
                        className="inline-flex h-7 w-7 cursor-pointer items-center justify-center rounded-md text-neutral-400 hover:bg-rose-50 hover:text-rose-600"
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="rounded-2xl border border-neutral-200 bg-white p-5 shadow-sm">
        <div className="flex items-center gap-2">
          <CircleDollarSign className="h-4 w-4 text-neutral-600" />
          <h3 className="text-sm font-semibold text-neutral-900">Observed usage</h3>
        </div>
        <p className="mt-1 text-xs text-neutral-500">
          Settled assistant and compaction requests across stored sessions. Subagent usage counts toward the verified chat that delegated it.
        </p>
        {portfolio.usage.length === 0 ? (
          <p className="mt-4 text-xs text-neutral-500">No model usage has been recorded yet.</p>
        ) : (
          <div className="mt-3 overflow-x-auto">
            <table className="w-full min-w-[38rem] text-left text-xs">
              <thead className="text-[0.6875rem] text-neutral-500">
                <tr>
                  <th className="pb-2 pr-3 font-medium">Model</th>
                  <th className="pb-2 pr-3 text-right font-medium">Requests</th>
                  <th className="pb-2 pr-3 text-right font-medium">Tokens</th>
                  <th className="pb-2 text-right font-medium">Estimated cost</th>
                </tr>
              </thead>
              <tbody>
                {portfolio.usage.map((row) => (
                  <tr key={`${row.provider}/${row.model}`} className="border-t border-neutral-100">
                    <td className="py-2 pr-3">
                      <span className="font-medium text-neutral-800">{row.provider}</span><span className="text-neutral-400"> / </span><span className="font-mono text-[0.6875rem] text-neutral-600">{row.model}</span>
                    </td>
                    <td className="py-2 pr-3 text-right tabular-nums text-neutral-600">{row.requests}</td>
                    <td className="py-2 pr-3 text-right tabular-nums text-neutral-600">{formatTokens(row.inputTokens + row.outputTokens + row.cacheReadTokens + row.cacheWriteTokens)}</td>
                    <td className={cn('py-2 text-right tabular-nums', row.priced ? 'text-neutral-800' : 'text-amber-700')}>
                      {row.priced ? formatUsd(row.estimatedCostUsd ?? 0) : 'unpriced'}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <div className="flex flex-wrap items-center justify-between gap-3 border-t border-neutral-200 pt-4">
        <p className="text-xs text-neutral-500">
          Cost per verified change = total estimated cost of sessions whose latest receipt is fully proven ÷ number of those sessions. Unpriced usage makes the number unavailable rather than understated.
        </p>
        <Button disabled={saving || !dirty} onClick={() => void save()}>
          {saving ? 'Saving…' : 'Save portfolio & prices'}
        </Button>
      </div>
    </div>
  );
}

function SummaryCard({ label, value, detail }: { label: string; value: string; detail: string }) {
  return (
    <div className="rounded-2xl border border-neutral-200 bg-white p-4 shadow-sm">
      <p className="text-[0.6875rem] font-medium uppercase tracking-wide text-neutral-500">{label}</p>
      <p className="mt-1 font-serif text-2xl leading-tight text-neutral-900">{value}</p>
      <p className="mt-1 text-[0.6875rem] leading-relaxed text-neutral-500">{detail}</p>
    </div>
  );
}

function formatUsd(amount: number) {
  if (amount !== 0 && amount < 0.01) return `$${amount.toFixed(4)}`;
  return `$${amount.toFixed(2)}`;
}

function formatTokens(tokens: number) {
  if (tokens >= 1_000_000) return `${(tokens / 1_000_000).toFixed(2)}M`;
  if (tokens >= 1_000) return `${(tokens / 1_000).toFixed(1)}K`;
  return tokens.toLocaleString();
}
