import React, { useCallback, useEffect, useState } from 'react';
import {
  ActivityIndicator,
  Alert,
  Modal,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  TouchableOpacity,
  View,
} from 'react-native';
import { mobileApi } from '../api/client';
import type { HostServiceItem, ManagedServiceConfig, ServicesListResponse, UpdateStatus } from '../api/types';
import { useMobileStore } from '../store/useMobileStore';

export function ServicesScreen() {
  const { palette, activeEnv, upsertEnvironment } = useMobileStore();

  const [updateStatus, setUpdateStatus] = useState<UpdateStatus | null>(null);
  const [servicesData, setServicesData] = useState<ServicesListResponse | null>(null);
  const [busyLabel, setBusyLabel] = useState<string | null>(null);
  const [logModal, setLogModal] = useState<{ title: string; output: string } | null>(null);

  // Add custom service modal
  const [addOpen, setAddOpen] = useState(false);
  const [svcDraft, setSvcDraft] = useState<ManagedServiceConfig>({
    name: '',
    workingDirectory: '',
    updateCommand: '',
    restartCommand: '',
    statusCommand: '',
    logsCommand: '',
  });

  const loadAll = useCallback(async (refreshTools = false) => {
    if (!activeEnv) return;
    try {
      const [upd, svcs] = await Promise.all([
        mobileApi.updateStatus(activeEnv),
        mobileApi.listServices(activeEnv, refreshTools),
      ]);
      setUpdateStatus(upd);
      setServicesData(svcs);
    } catch {
      // handled per action
    }
  }, [activeEnv]);

  useEffect(() => {
    void loadAll(false);
  }, [loadAll]);

  if (!activeEnv) return null;

  const handleCheckBlazorlyUpdate = async () => {
    setBusyLabel('Checking Blazorly release…');
    try {
      const st = await mobileApi.checkUpdate(activeEnv);
      setUpdateStatus(st);
    } catch (err) {
      Alert.alert('Update Check Failed', err instanceof Error ? err.message : 'Error');
    } finally {
      setBusyLabel(null);
    }
  };

  const handleInstallBlazorlyUpdate = async () => {
    setBusyLabel('Updating Blazorly on remote host…');
    try {
      const st = await mobileApi.installUpdate(activeEnv);
      setUpdateStatus(st);
      if (st.updateLog) {
        setLogModal({ title: 'Blazorly Updater Log', output: st.updateLog });
      }
    } catch (err) {
      Alert.alert('Update Failed', err instanceof Error ? err.message : 'Error');
    } finally {
      setBusyLabel(null);
    }
  };

  const handleRestartRemoteEngine = async () => {
    setBusyLabel(`Restarting ${activeEnv.name}…`);
    try {
      const res = await mobileApi.restartEngine(activeEnv);
      if (!res.ok) {
        setBusyLabel(null);
        Alert.alert('Restart Blocked', res.error ?? 'Could not restart');
        return;
      }
      // Poll until remote host comes back online
      const started = Date.now();
      const poll = async () => {
        try {
          const info = await mobileApi.systemInfo(activeEnv);
          upsertEnvironment({ ...activeEnv, version: info.displayVersion, online: true }, false);
          setBusyLabel(null);
          await loadAll(false);
          Alert.alert('Remote Engine Restarted', `${info.machineName} is now running ${info.displayVersion}.`);
          return;
        } catch {
          // still restarting
        }
        if (Date.now() - started < 35_000) {
          setTimeout(() => void poll(), 1000);
        } else {
          setBusyLabel(null);
          Alert.alert('Still Restarting', 'Check connection in a few seconds.');
        }
      };
      setTimeout(() => void poll(), 1400);
    } catch (err) {
      setBusyLabel(null);
      Alert.alert('Restart Error', err instanceof Error ? err.message : 'Could not restart');
    }
  };

  const handleDaemon = async (action: string) => {
    setBusyLabel(`Running daemon ${action}…`);
    try {
      const res = await mobileApi.controlDaemon(activeEnv, action);
      await loadAll(false);
      if (action === 'logs') setLogModal({ title: 'Blazorly Daemon Logs', output: res.output });
      else if (!res.ok) Alert.alert('Daemon Error', res.output);
    } catch (err) {
      Alert.alert('Daemon Error', err instanceof Error ? err.message : 'Failed');
    } finally {
      setBusyLabel(null);
    }
  };

  const handleServiceAction = async (svc: HostServiceItem, action: 'start' | 'stop' | 'restart' | 'update' | 'logs') => {
    setBusyLabel(`${svc.name}: ${action}…`);
    try {
      const res = await mobileApi.serviceAction(activeEnv, svc.id, action);
      await loadAll(false);
      if (action === 'logs' || action === 'update' || !res.ok) {
        setLogModal({ title: `${svc.name} — ${action}`, output: res.output });
      }
    } catch (err) {
      Alert.alert('Service Action Failed', err instanceof Error ? err.message : 'Failed');
    } finally {
      setBusyLabel(null);
    }
  };

  const handleSaveCustomService = async () => {
    if (!svcDraft.name.trim()) return;
    setBusyLabel('Saving service…');
    try {
      await mobileApi.saveService(activeEnv, svcDraft);
      setAddOpen(false);
      setSvcDraft({ name: '', workingDirectory: '', updateCommand: '', restartCommand: '', statusCommand: '', logsCommand: '' });
      await loadAll(false);
    } catch (err) {
      Alert.alert('Error', err instanceof Error ? err.message : 'Could not save service');
    } finally {
      setBusyLabel(null);
    }
  };

  const handleUpdateCli = async (toolId: string, toolName: string) => {
    setBusyLabel(`Updating ${toolName}…`);
    try {
      const res = await mobileApi.updateCliTool(activeEnv, toolId);
      await loadAll(true);
      setLogModal({ title: `${toolName} Update`, output: res.output });
    } catch (err) {
      Alert.alert('CLI Update Failed', err instanceof Error ? err.message : 'Failed');
    } finally {
      setBusyLabel(null);
    }
  };

  const daemon = servicesData?.daemon;
  const updState = (updateStatus?.state ?? 'unknown').toLowerCase();

  return (
    <ScrollView style={{ flex: 1, backgroundColor: palette.bg }} contentContainerStyle={{ padding: 14, gap: 14, paddingBottom: 36 }}>
      {busyLabel && (
        <View style={[styles.busyBanner, { backgroundColor: palette.card, borderColor: palette.accent }]}>
          <ActivityIndicator size="small" color={palette.accent} />
          <Text style={{ color: palette.text, fontSize: 12, fontWeight: '600' }}>{busyLabel}</Text>
        </View>
      )}

      {/* 1. Remote Blazorly Engine Self-Update & Restart */}
      <View style={[styles.card, { backgroundColor: palette.card, borderColor: palette.border }]}>
        <Text style={[styles.cardTitle, { color: palette.text }]}>
          Blazorly Engine ({updateStatus?.displayVersion ?? activeEnv.version ?? '…'})
        </Text>
        <Text style={{ color: palette.textMuted, fontSize: 12 }}>
          {updateStatus?.message ?? 'Check GitHub Releases and update Blazorly remotely.'}
        </Text>
        <View style={styles.btnWrap}>
          <TouchableOpacity
            onPress={() => void handleCheckBlazorlyUpdate()}
            style={[styles.outlineBtn, { borderColor: palette.border }]}
          >
            <Text style={{ color: palette.text, fontSize: 12, fontWeight: '600' }}>Check Updates</Text>
          </TouchableOpacity>

          {updState === 'available' && !updateStatus?.updateBlockedReason && (
            <TouchableOpacity
              onPress={() => void handleInstallBlazorlyUpdate()}
              style={[styles.solidBtn, { backgroundColor: palette.accent }]}
            >
              <Text style={{ color: '#fff', fontSize: 12, fontWeight: '700' }}>
                Update to {updateStatus?.latestVersion}
              </Text>
            </TouchableOpacity>
          )}

          <TouchableOpacity
            onPress={() => void handleRestartRemoteEngine()}
            style={[styles.solidBtn, { backgroundColor: palette.primary }]}
          >
            <Text style={{ color: palette.primaryText, fontSize: 12, fontWeight: '700' }}>Restart Engine</Text>
          </TouchableOpacity>
        </View>
      </View>

      {/* 2. Blazorly OS Background Service (`systemd` / `launchd`) */}
      <View style={[styles.card, { backgroundColor: palette.card, borderColor: palette.border }]}>
        <Text style={[styles.cardTitle, { color: palette.text }]}>
          Background Daemon ({daemon?.kind ?? '…'})
        </Text>
        <Text style={{ color: palette.textMuted, fontSize: 12 }}>
          {daemon?.message ?? 'Loading daemon state…'}
        </Text>
        <View style={styles.btnWrap}>
          {daemon && !daemon.installed ? (
            <TouchableOpacity
              onPress={() => void handleDaemon('install')}
              style={[styles.solidBtn, { backgroundColor: palette.primary }]}
            >
              <Text style={{ color: palette.primaryText, fontSize: 12, fontWeight: '700' }}>
                Install Background Service
              </Text>
            </TouchableOpacity>
          ) : (
            daemon && (
              <>
                {!daemon.running ? (
                  <TouchableOpacity
                    onPress={() => void handleDaemon('start')}
                    style={[styles.solidBtn, { backgroundColor: palette.primary }]}
                  >
                    <Text style={{ color: palette.primaryText, fontSize: 12, fontWeight: '700' }}>Start Service</Text>
                  </TouchableOpacity>
                ) : (
                  <TouchableOpacity
                    onPress={() => void handleDaemon('stop')}
                    style={[styles.outlineBtn, { borderColor: palette.border }]}
                  >
                    <Text style={{ color: palette.text, fontSize: 12, fontWeight: '600' }}>Stop</Text>
                  </TouchableOpacity>
                )}
                <TouchableOpacity
                  onPress={() => void handleDaemon('restart')}
                  style={[styles.outlineBtn, { borderColor: palette.border }]}
                >
                  <Text style={{ color: palette.text, fontSize: 12, fontWeight: '600' }}>Restart</Text>
                </TouchableOpacity>
                <TouchableOpacity
                  onPress={() => void handleDaemon('logs')}
                  style={[styles.outlineBtn, { borderColor: palette.border }]}
                >
                  <Text style={{ color: palette.text, fontSize: 12, fontWeight: '600' }}>Logs</Text>
                </TouchableOpacity>
                <TouchableOpacity
                  onPress={() => void handleDaemon('uninstall')}
                  style={[styles.outlineBtn, { borderColor: palette.border }]}
                >
                  <Text style={{ color: palette.danger, fontSize: 12, fontWeight: '600' }}>Uninstall</Text>
                </TouchableOpacity>
              </>
            )
          )}
        </View>
      </View>

      {/* 3. Remote Host & Docker Compose Services */}
      <View style={[styles.card, { backgroundColor: palette.card, borderColor: palette.border }]}>
        <View style={{ flexDirection: 'row', justifyContent: 'space-between', alignItems: 'center' }}>
          <Text style={[styles.cardTitle, { color: palette.text }]}>
            Remote Machine Services ({servicesData?.services.length ?? 0})
          </Text>
          <TouchableOpacity
            onPress={() => setAddOpen(true)}
            style={[styles.solidBtn, { backgroundColor: palette.primary }]}
          >
            <Text style={{ color: palette.primaryText, fontSize: 11, fontWeight: '700' }}>+ Add Service</Text>
          </TouchableOpacity>
        </View>

        {(servicesData?.services ?? []).length === 0 ? (
          <Text style={{ color: palette.textMuted, fontSize: 12 }}>
            Docker Compose workspaces, Linux systemd user services, and custom services appear here.
          </Text>
        ) : (
          servicesData?.services.map((svc) => (
            <View
              key={svc.id}
              style={[styles.serviceBox, { backgroundColor: palette.surface, borderColor: palette.border }]}
            >
              <Text style={{ color: palette.text, fontWeight: '700', fontSize: 13 }}>
                {svc.status === 'running' ? '🟢 ' : '⚪ '}
                {svc.name} <Text style={{ color: palette.textMuted, fontSize: 11 }}>[{svc.source}]</Text>
              </Text>
              <Text style={{ color: palette.textMuted, fontSize: 11, fontFamily: 'monospace' }} numberOfLines={1}>
                {svc.workingDirectory}
              </Text>
              <View style={[styles.btnWrap, { marginTop: 6 }]}>
                {svc.canUpdate && (
                  <TouchableOpacity
                    onPress={() => void handleServiceAction(svc, 'update')}
                    style={[styles.solidBtn, { backgroundColor: palette.accent }]}
                  >
                    <Text style={{ color: '#fff', fontSize: 11, fontWeight: '700' }}>Update</Text>
                  </TouchableOpacity>
                )}
                {svc.canRestart && (
                  <TouchableOpacity
                    onPress={() => void handleServiceAction(svc, 'restart')}
                    style={[styles.outlineBtn, { borderColor: palette.border }]}
                  >
                    <Text style={{ color: palette.text, fontSize: 11, fontWeight: '600' }}>Restart</Text>
                  </TouchableOpacity>
                )}
                {svc.canStart && svc.status !== 'running' && (
                  <TouchableOpacity
                    onPress={() => void handleServiceAction(svc, 'start')}
                    style={[styles.outlineBtn, { borderColor: palette.border }]}
                  >
                    <Text style={{ color: palette.text, fontSize: 11, fontWeight: '600' }}>Start</Text>
                  </TouchableOpacity>
                )}
                {svc.canStop && svc.status === 'running' && (
                  <TouchableOpacity
                    onPress={() => void handleServiceAction(svc, 'stop')}
                    style={[styles.outlineBtn, { borderColor: palette.border }]}
                  >
                    <Text style={{ color: palette.text, fontSize: 11, fontWeight: '600' }}>Stop</Text>
                  </TouchableOpacity>
                )}
                {svc.canLogs && (
                  <TouchableOpacity
                    onPress={() => void handleServiceAction(svc, 'logs')}
                    style={[styles.outlineBtn, { borderColor: palette.border }]}
                  >
                    <Text style={{ color: palette.text, fontSize: 11, fontWeight: '600' }}>Logs</Text>
                  </TouchableOpacity>
                )}
                {svc.editable && (
                  <TouchableOpacity
                    onPress={() => void mobileApi.removeService(activeEnv, svc.id).then(() => loadAll(false))}
                    style={[styles.outlineBtn, { borderColor: palette.border }]}
                  >
                    <Text style={{ color: palette.danger, fontSize: 11, fontWeight: '600' }}>Delete</Text>
                  </TouchableOpacity>
                )}
              </View>
            </View>
          ))
        )}
      </View>

      {/* 4. Agent & Dev CLIs */}
      <View style={[styles.card, { backgroundColor: palette.card, borderColor: palette.border }]}>
        <Text style={[styles.cardTitle, { color: palette.text }]}>Agent &amp; Host CLIs</Text>
        {(servicesData?.cliTools ?? []).map((tool) => (
          <View key={tool.id} style={styles.cliRow}>
            <View style={{ flex: 1 }}>
              <Text style={{ color: palette.text, fontWeight: '600', fontSize: 13 }}>{tool.name}</Text>
              <Text style={{ color: palette.textMuted, fontSize: 11, fontFamily: 'monospace' }} numberOfLines={1}>
                {tool.installed ? tool.version ?? 'installed' : 'not installed'}
              </Text>
            </View>
            {tool.canUpdate && (
              <TouchableOpacity
                onPress={() => void handleUpdateCli(tool.id, tool.name)}
                style={[styles.outlineBtn, { borderColor: palette.border }]}
              >
                <Text style={{ color: palette.text, fontSize: 11, fontWeight: '600' }}>Update</Text>
              </TouchableOpacity>
            )}
          </View>
        ))}
      </View>

      {/* Output Log Modal */}
      <Modal visible={Boolean(logModal)} animationType="slide" onRequestClose={() => setLogModal(null)}>
        <View style={{ flex: 1, backgroundColor: palette.terminalBg, paddingTop: 52 }}>
          <View style={styles.modalHeader}>
            <Text style={{ color: '#fff', fontWeight: '700', fontSize: 15 }}>{logModal?.title}</Text>
            <TouchableOpacity onPress={() => setLogModal(null)}>
              <Text style={{ color: palette.accent, fontWeight: '700' }}>Close</Text>
            </TouchableOpacity>
          </View>
          <ScrollView contentContainerStyle={{ padding: 14 }}>
            <Text style={{ color: palette.terminalText, fontFamily: 'monospace', fontSize: 11.5, lineHeight: 17 }}>
              {logModal?.output || 'No output.'}
            </Text>
          </ScrollView>
        </View>
      </Modal>

      {/* Add Custom Service Modal */}
      <Modal visible={addOpen} animationType="slide" onRequestClose={() => setAddOpen(false)}>
        <View style={{ flex: 1, backgroundColor: palette.bg, paddingTop: 52, paddingHorizontal: 16, gap: 10 }}>
          <View style={{ flexDirection: 'row', justifyContent: 'space-between', alignItems: 'center', marginBottom: 6 }}>
            <Text style={{ color: palette.text, fontWeight: '700', fontSize: 16 }}>Add Remote Service</Text>
            <TouchableOpacity onPress={() => setAddOpen(false)}>
              <Text style={{ color: palette.textMuted, fontWeight: '600' }}>Cancel</Text>
            </TouchableOpacity>
          </View>
          <TextInput
            value={svcDraft.name}
            onChangeText={(name) => setSvcDraft({ ...svcDraft, name })}
            placeholder="Service Name (e.g. Web API / Worker)"
            placeholderTextColor={palette.textMuted}
            style={[styles.input, { color: palette.text, borderColor: palette.border, backgroundColor: palette.card }]}
          />
          <TextInput
            value={svcDraft.workingDirectory}
            onChangeText={(workingDirectory) => setSvcDraft({ ...svcDraft, workingDirectory })}
            placeholder="Working directory (/home/user/app)"
            placeholderTextColor={palette.textMuted}
            autoCapitalize="none"
            style={[styles.input, { color: palette.text, borderColor: palette.border, backgroundColor: palette.card }]}
          />
          <TextInput
            value={svcDraft.updateCommand ?? ''}
            onChangeText={(updateCommand) => setSvcDraft({ ...svcDraft, updateCommand })}
            placeholder="Update command (git pull && docker compose up -d)"
            placeholderTextColor={palette.textMuted}
            autoCapitalize="none"
            style={[styles.input, { color: palette.text, borderColor: palette.border, backgroundColor: palette.card }]}
          />
          <TextInput
            value={svcDraft.restartCommand ?? ''}
            onChangeText={(restartCommand) => setSvcDraft({ ...svcDraft, restartCommand })}
            placeholder="Restart command (systemctl --user restart app)"
            placeholderTextColor={palette.textMuted}
            autoCapitalize="none"
            style={[styles.input, { color: palette.text, borderColor: palette.border, backgroundColor: palette.card }]}
          />
          <TextInput
            value={svcDraft.logsCommand ?? ''}
            onChangeText={(logsCommand) => setSvcDraft({ ...svcDraft, logsCommand })}
            placeholder="Logs command (journalctl --user -u app -n 100)"
            placeholderTextColor={palette.textMuted}
            autoCapitalize="none"
            style={[styles.input, { color: palette.text, borderColor: palette.border, backgroundColor: palette.card }]}
          />
          <TouchableOpacity
            onPress={() => void handleSaveCustomService()}
            style={[styles.solidBtn, { backgroundColor: palette.primary, paddingVertical: 13, alignItems: 'center' }]}
          >
            <Text style={{ color: palette.primaryText, fontWeight: '700' }}>Save Service</Text>
          </TouchableOpacity>
        </View>
      </Modal>
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  busyBanner: {
    flexDirection: 'row',
    alignItems: 'center',
    gap: 10,
    padding: 11,
    borderRadius: 12,
    borderWidth: 1,
  },
  card: { borderRadius: 16, borderWidth: 1, padding: 14, gap: 10 },
  cardTitle: { fontSize: 15, fontWeight: '700' },
  btnWrap: { flexDirection: 'row', flexWrap: 'wrap', gap: 8 },
  outlineBtn: { paddingHorizontal: 11, paddingVertical: 7, borderRadius: 8, borderWidth: 1 },
  solidBtn: { paddingHorizontal: 12, paddingVertical: 7, borderRadius: 8 },
  serviceBox: { padding: 11, borderRadius: 12, borderWidth: 1, gap: 3 },
  cliRow: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between', paddingVertical: 6 },
  modalHeader: {
    flexDirection: 'row',
    justifyContent: 'space-between',
    alignItems: 'center',
    paddingHorizontal: 16,
    paddingBottom: 12,
    borderBottomWidth: 1,
    borderBottomColor: '#272732',
  },
  input: { borderWidth: 1, borderRadius: 10, paddingHorizontal: 12, paddingVertical: 10, fontSize: 13 },
});
