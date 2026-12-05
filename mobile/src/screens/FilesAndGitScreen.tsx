import React, { useCallback, useEffect, useState } from 'react';
import {
  Alert,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  TouchableOpacity,
  View,
} from 'react-native';
import { mobileApi } from '../api/client';
import type {
  GitStatusResponse,
  HostBrowseResponse,
  WorkspaceFileDocument,
  WorkspaceFileEntry,
} from '../api/types';
import { useMobileStore } from '../store/useMobileStore';

export function FilesAndGitScreen() {
  const { palette, activeEnv, activeWorkspaceId, setActiveWorkspace } = useMobileStore();

  const [subTab, setSubTab] = useState<'files' | 'git' | 'browse'>('files');

  // Workspace files state
  const [relDir, setRelDir] = useState('');
  const [entries, setEntries] = useState<WorkspaceFileEntry[]>([]);
  const [openDoc, setOpenDoc] = useState<WorkspaceFileDocument | null>(null);
  const [docDraft, setDocDraft] = useState('');
  const [savingFile, setSavingFile] = useState(false);

  // Git state
  const [gitStatus, setGitStatus] = useState<GitStatusResponse | null>(null);
  const [selectedDiffPath, setSelectedDiffPath] = useState<string | null>(null);
  const [diffText, setDiffText] = useState('');

  // Remote host folder browser state (`/api/host.browse`)
  const [hostBrowse, setHostBrowse] = useState<HostBrowseResponse | null>(null);
  const [newWsName, setNewWsName] = useState('');

  const loadFiles = useCallback(async (dir = '') => {
    if (!activeEnv || !activeWorkspaceId) return;
    try {
      const res = await mobileApi.listFiles(activeEnv, activeWorkspaceId, dir || undefined);
      setRelDir(res.path);
      setEntries(res.entries);
    } catch {
      setEntries([]);
    }
  }, [activeEnv, activeWorkspaceId]);

  const loadGit = useCallback(async () => {
    if (!activeEnv || !activeWorkspaceId) return;
    try {
      const st = await mobileApi.gitStatus(activeEnv, activeWorkspaceId);
      setGitStatus(st);
    } catch {
      setGitStatus(null);
    }
  }, [activeEnv, activeWorkspaceId]);

  const loadHostBrowse = useCallback(async (targetPath?: string) => {
    if (!activeEnv) return;
    try {
      const res = await mobileApi.browseHost(activeEnv, targetPath);
      setHostBrowse(res);
      const leaf = res.path.split(/[\\/]/).filter(Boolean).pop() ?? 'workspace';
      setNewWsName(leaf);
    } catch (err) {
      Alert.alert('Browse Error', err instanceof Error ? err.message : 'Could not browse host');
    }
  }, [activeEnv]);

  useEffect(() => {
    setOpenDoc(null);
    setSelectedDiffPath(null);
    if (subTab === 'files') void loadFiles('');
    else if (subTab === 'git') void loadGit();
    else void loadHostBrowse();
  }, [subTab, loadFiles, loadGit, loadHostBrowse]);

  const handleOpenFile = async (entry: WorkspaceFileEntry) => {
    if (!activeEnv || !activeWorkspaceId) return;
    if (entry.isDirectory) {
      await loadFiles(entry.relativePath);
      return;
    }
    try {
      const doc = await mobileApi.readFile(activeEnv, activeWorkspaceId, entry.relativePath);
      setOpenDoc(doc);
      setDocDraft(doc.text);
    } catch (err) {
      Alert.alert('Read Error', err instanceof Error ? err.message : 'Could not read file');
    }
  };

  const handleSaveFile = async () => {
    if (!activeEnv || !activeWorkspaceId || !openDoc) return;
    setSavingFile(true);
    try {
      const res = await mobileApi.writeFile(
        activeEnv,
        activeWorkspaceId,
        openDoc.relativePath,
        docDraft,
        openDoc.version,
      );
      setOpenDoc({ ...openDoc, text: docDraft, version: res.version });
      Alert.alert('Saved', openDoc.relativePath);
    } catch (err) {
      Alert.alert('Save Error', err instanceof Error ? err.message : 'Could not save file');
    } finally {
      setSavingFile(false);
    }
  };

  const handleViewDiff = async (path: string, staged: boolean, untracked: boolean) => {
    if (!activeEnv || !activeWorkspaceId) return;
    setSelectedDiffPath(path);
    try {
      const res = await mobileApi.gitDiff(activeEnv, activeWorkspaceId, path, staged, untracked);
      setDiffText(res.binary ? '(Binary file)' : res.diff || '(Empty diff)');
    } catch (err) {
      setDiffText(err instanceof Error ? err.message : 'Could not load diff');
    }
  };

  const handleAddWorkspaceFromBrowse = async () => {
    if (!activeEnv || !hostBrowse?.path) return;
    try {
      const added = await mobileApi.addWorkspace(activeEnv, newWsName.trim() || 'Workspace', hostBrowse.path);
      setActiveWorkspace(added.id);
      setSubTab('files');
      Alert.alert('Workspace Added', `${added.name}\n${added.root}`);
    } catch (err) {
      Alert.alert('Error', err instanceof Error ? err.message : 'Could not add workspace');
    }
  };

  if (!activeEnv) return null;

  return (
    <View style={{ flex: 1, backgroundColor: palette.bg }}>
      {/* Top 3-way subtab */}
      <View style={[styles.topStrip, { backgroundColor: palette.surface, borderBottomColor: palette.border }]}>
        {(['files', 'git', 'browse'] as const).map((t) => (
          <TouchableOpacity
            key={t}
            onPress={() => setSubTab(t)}
            style={[
              styles.tabPill,
              {
                backgroundColor: subTab === t ? palette.card : 'transparent',
                borderColor: subTab === t ? palette.border : 'transparent',
              },
            ]}
          >
            <Text style={{ color: palette.text, fontSize: 12, fontWeight: '700' }}>
              {t === 'files' ? 'Files' : t === 'git' ? 'Git Diffs' : '+ Remote Folder'}
            </Text>
          </TouchableOpacity>
        ))}
      </View>

      {subTab === 'files' ? (
        openDoc ? (
          <View style={{ flex: 1 }}>
            <View style={[styles.docHeader, { borderBottomColor: palette.border, backgroundColor: palette.card }]}>
              <TouchableOpacity onPress={() => setOpenDoc(null)}>
                <Text style={{ color: palette.accent, fontWeight: '600', fontSize: 13 }}>← Tree</Text>
              </TouchableOpacity>
              <Text style={{ color: palette.text, fontSize: 12, fontWeight: '600', flex: 1 }} numberOfLines={1}>
                {openDoc.relativePath}
              </Text>
              {!openDoc.binary && !openDoc.tooLarge && (
                <TouchableOpacity
                  disabled={savingFile || docDraft === openDoc.text}
                  onPress={() => void handleSaveFile()}
                  style={[styles.saveBtn, { backgroundColor: palette.primary, opacity: docDraft !== openDoc.text ? 1 : 0.4 }]}
                >
                  <Text style={{ color: palette.primaryText, fontSize: 12, fontWeight: '700' }}>
                    {savingFile ? 'Saving…' : 'Save'}
                  </Text>
                </TouchableOpacity>
              )}
            </View>
            <TextInput
              value={openDoc.binary ? '(Binary file)' : docDraft}
              onChangeText={setDocDraft}
              editable={!openDoc.binary && !openDoc.tooLarge}
              multiline
              autoCapitalize="none"
              autoCorrect={false}
              style={[styles.codeEditor, { color: palette.text, backgroundColor: palette.bg }]}
            />
          </View>
        ) : (
          <ScrollView contentContainerStyle={{ padding: 12, gap: 6 }}>
            {relDir !== '' && (
              <TouchableOpacity
                onPress={() => {
                  const parent = relDir.includes('/') ? relDir.slice(0, relDir.lastIndexOf('/')) : '';
                  void loadFiles(parent);
                }}
                style={[styles.rowItem, { backgroundColor: palette.card, borderColor: palette.border }]}
              >
                <Text style={{ color: palette.accent, fontWeight: '600' }}>↑ .. ({relDir})</Text>
              </TouchableOpacity>
            )}
            {entries.map((entry) => (
              <TouchableOpacity
                key={entry.relativePath}
                onPress={() => void handleOpenFile(entry)}
                style={[styles.rowItem, { backgroundColor: palette.card, borderColor: palette.border }]}
              >
                <Text style={{ color: palette.text, fontSize: 13, fontWeight: entry.isDirectory ? '700' : '400' }}>
                  {entry.isDirectory ? '📁 ' : '📄 '}
                  {entry.name}
                </Text>
              </TouchableOpacity>
            ))}
          </ScrollView>
        )
      ) : subTab === 'git' ? (
        selectedDiffPath ? (
          <View style={{ flex: 1 }}>
            <View style={[styles.docHeader, { borderBottomColor: palette.border, backgroundColor: palette.card }]}>
              <TouchableOpacity onPress={() => setSelectedDiffPath(null)}>
                <Text style={{ color: palette.accent, fontWeight: '600', fontSize: 13 }}>← Changes</Text>
              </TouchableOpacity>
              <Text style={{ color: palette.text, fontSize: 12, fontWeight: '600', flex: 1 }} numberOfLines={1}>
                {selectedDiffPath}
              </Text>
            </View>
            <ScrollView style={{ flex: 1, backgroundColor: palette.terminalBg }} contentContainerStyle={{ padding: 12 }}>
              <Text style={{ color: palette.terminalText, fontFamily: PlatformFontMono, fontSize: 11, lineHeight: 16 }}>
                {diffText}
              </Text>
            </ScrollView>
          </View>
        ) : (
          <ScrollView contentContainerStyle={{ padding: 12, gap: 8 }}>
            {!gitStatus?.isRepository ? (
              <Text style={{ color: palette.textMuted, textAlign: 'center', marginTop: 20 }}>
                Current workspace is not a Git repository.
              </Text>
            ) : (
              <>
                <Text style={{ color: palette.textMuted, fontSize: 12, fontWeight: '600' }}>
                  Branch: {gitStatus.branch} · {gitStatus.total} changed file(s)
                </Text>
                {gitStatus.staged.map((c) => (
                  <TouchableOpacity
                    key={`s:${c.path}`}
                    onPress={() => void handleViewDiff(c.path, true, false)}
                    style={[styles.rowItem, { backgroundColor: palette.card, borderColor: palette.border }]}
                  >
                    <Text style={{ color: palette.success, fontSize: 12, fontWeight: '600' }}>
                      [staged] {c.display || c.path}
                    </Text>
                  </TouchableOpacity>
                ))}
                {gitStatus.unstaged.map((c) => (
                  <TouchableOpacity
                    key={`u:${c.path}`}
                    onPress={() => void handleViewDiff(c.path, false, false)}
                    style={[styles.rowItem, { backgroundColor: palette.card, borderColor: palette.border }]}
                  >
                    <Text style={{ color: palette.warning, fontSize: 12, fontWeight: '600' }}>
                      [modified] {c.display || c.path}
                    </Text>
                  </TouchableOpacity>
                ))}
                {gitStatus.untracked.map((c) => (
                  <TouchableOpacity
                    key={`n:${c.path}`}
                    onPress={() => void handleViewDiff(c.path, false, true)}
                    style={[styles.rowItem, { backgroundColor: palette.card, borderColor: palette.border }]}
                  >
                    <Text style={{ color: palette.text, fontSize: 12 }}>[untracked] {c.display || c.path}</Text>
                  </TouchableOpacity>
                ))}
              </>
            )}
          </ScrollView>
        )
      ) : (
        /* Remote Folder Browser */
        <ScrollView contentContainerStyle={{ padding: 12, gap: 8 }}>
          <View style={[styles.addWsBox, { backgroundColor: palette.card, borderColor: palette.border }]}>
            <Text style={{ color: palette.textMuted, fontSize: 11 }}>Remote path on {activeEnv.name}:</Text>
            <Text style={{ color: palette.text, fontFamily: PlatformFontMono, fontSize: 12, fontWeight: '600' }}>
              {hostBrowse?.path ?? '…'}
            </Text>
            <View style={{ flexDirection: 'row', gap: 8, marginTop: 6 }}>
              <TextInput
                value={newWsName}
                onChangeText={setNewWsName}
                placeholder="Workspace name"
                placeholderTextColor={palette.textMuted}
                style={[styles.nameInput, { color: palette.text, borderColor: palette.border, backgroundColor: palette.surface }]}
              />
              <TouchableOpacity
                onPress={() => void handleAddWorkspaceFromBrowse()}
                style={[styles.saveBtn, { backgroundColor: palette.primary, justifyContent: 'center' }]}
              >
                <Text style={{ color: palette.primaryText, fontWeight: '700', fontSize: 12 }}>Open Folder</Text>
              </TouchableOpacity>
            </View>
          </View>

          {hostBrowse?.parent && (
            <TouchableOpacity
              onPress={() => void loadHostBrowse(hostBrowse.parent!)}
              style={[styles.rowItem, { backgroundColor: palette.card, borderColor: palette.border }]}
            >
              <Text style={{ color: palette.accent, fontWeight: '600' }}>↑ Parent ({hostBrowse.parent})</Text>
            </TouchableOpacity>
          )}

          {hostBrowse?.entries
            .filter((e) => e.isDirectory)
            .map((dir) => (
              <TouchableOpacity
                key={dir.fullPath}
                onPress={() => void loadHostBrowse(dir.fullPath)}
                style={[styles.rowItem, { backgroundColor: palette.card, borderColor: palette.border }]}
              >
                <Text style={{ color: palette.text, fontSize: 13, fontWeight: '600' }}>📁 {dir.name}</Text>
              </TouchableOpacity>
            ))}
        </ScrollView>
      )}
    </View>
  );
}

const PlatformFontMono = 'monospace';

const styles = StyleSheet.create({
  topStrip: {
    flexDirection: 'row',
    padding: 8,
    gap: 6,
    borderBottomWidth: 1,
  },
  tabPill: {
    flex: 1,
    paddingVertical: 7,
    borderRadius: 9,
    borderWidth: 1,
    alignItems: 'center',
  },
  rowItem: { padding: 12, borderRadius: 10, borderWidth: 1 },
  docHeader: {
    flexDirection: 'row',
    alignItems: 'center',
    paddingHorizontal: 12,
    paddingVertical: 9,
    borderBottomWidth: 1,
    gap: 10,
  },
  saveBtn: { paddingHorizontal: 12, paddingVertical: 6, borderRadius: 8 },
  codeEditor: {
    flex: 1,
    padding: 12,
    fontFamily: PlatformFontMono,
    fontSize: 12,
    textAlignVertical: 'top',
  },
  addWsBox: { padding: 12, borderRadius: 12, borderWidth: 1, gap: 4 },
  nameInput: { flex: 1, borderWidth: 1, borderRadius: 8, paddingHorizontal: 10, paddingVertical: 7, fontSize: 13 },
});
