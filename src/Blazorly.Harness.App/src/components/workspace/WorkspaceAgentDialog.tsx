import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { RotateCcw } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { Workspace } from '@/api/types';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { ToolGroupPicker } from '@/components/settings/ToolGroupPicker';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { Textarea } from '@/components/ui/textarea';

interface WorkspaceAgentDialogProps {
  workspace: Workspace | null;
  onOpenChange: (open: boolean) => void;
}

export function WorkspaceAgentDialog({ workspace, onOpenChange }: WorkspaceAgentDialogProps) {
  const queryClient = useQueryClient();
  const { data: toolsData } = useQuery({
    queryKey: ['tools-list'],
    queryFn: api.listTools,
    enabled: Boolean(workspace),
  });

  const [prompt, setPrompt] = useState('');
  const [selectedTools, setSelectedTools] = useState<Set<string> | null>(null);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!workspace || !toolsData) return;
    setPrompt(workspace.systemPrompt?.trim() ? workspace.systemPrompt : toolsData.defaultSystemInstructions);
    const inherited = workspace.enabledTools ?? toolsData.defaultEnabledTools ?? null;
    setSelectedTools(inherited ? new Set(inherited) : null);
    setError(null);
  }, [workspace?.id, toolsData]);

  if (!workspace) return null;

  const allToolNames = toolsData?.tools.map((t) => t.name) ?? [];
  const activeCount = selectedTools ? selectedTools.size : allToolNames.length;

  const handleSave = async () => {
    setSaving(true);
    setError(null);
    try {
      const enabledList = selectedTools ? Array.from(selectedTools) : null;
      await api.updateWorkspaceAgentConfig(workspace.id, prompt, enabledList);
      await queryClient.invalidateQueries({ queryKey: ['workspaces'] });
      toast.success(`Saved agent setup for “${workspace.name}”`);
      onOpenChange(false);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to save workspace setup.');
    } finally {
      setSaving(false);
    }
  };

  return (
    <Dialog open={Boolean(workspace)} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-2xl" onPointerDownOutside={(e) => e.preventDefault()}>
        <DialogHeader>
          <DialogTitle>Agent setup · {workspace.name}</DialogTitle>
          <DialogDescription>
            Customize system instructions and available tools for chats in this workspace.
          </DialogDescription>
        </DialogHeader>

        <Tabs defaultValue="instructions" className="space-y-3">
          <TabsList>
            <TabsTrigger value="instructions">Instructions</TabsTrigger>
            <TabsTrigger value="tools">
              Tools <span className="tabular-nums text-muted-foreground">({activeCount}/{allToolNames.length})</span>
            </TabsTrigger>
          </TabsList>

          <TabsContent value="instructions" className="space-y-2.5">
            <div className="flex items-center justify-between">
              <span className="text-xs text-muted-foreground">
                Leaving the default text unchanged keeps following future harness improvements automatically.
              </span>
              {toolsData && (
                <Button
                  size="xs"
                  variant="ghost"
                  onClick={() => setPrompt(toolsData.defaultSystemInstructions)}
                >
                  <RotateCcw className="h-3.5 w-3.5" />
                  Reset default
                </Button>
              )}
            </div>
            <Textarea
              rows={10}
              value={prompt}
              onChange={(e) => setPrompt(e.target.value)}
              className="font-mono text-xs leading-relaxed"
            />
          </TabsContent>

          <TabsContent value="tools">
            <ToolGroupPicker
              groups={toolsData?.groups ?? []}
              allToolNames={allToolNames}
              selected={selectedTools}
              onChange={setSelectedTools}
              maxHeightClass="max-h-72"
            />
          </TabsContent>
        </Tabs>

        {error && (
          <div role="alert" className="rounded-lg border border-destructive/30 bg-destructive/10 px-3 py-2 text-xs text-destructive-text">
            {error}
          </div>
        )}

        <DialogFooter>
          <Button variant="outline" onClick={() => onOpenChange(false)} disabled={saving}>
            Cancel
          </Button>
          <Button onClick={handleSave} disabled={saving}>
            {saving ? 'Saving…' : 'Save setup'}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
