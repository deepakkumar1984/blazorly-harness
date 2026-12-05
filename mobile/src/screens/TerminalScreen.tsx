import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  Alert,
  KeyboardAvoidingView,
  Platform,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  TouchableOpacity,
  View,
} from 'react-native';
import { mobileApi } from '../api/client';
import type { ProjectCommand, RunSnapshot } from '../api/types';
import { useMobileStore } from '../store/useMobileStore';

export function TerminalScreen() {
  const { palette, activeEnv, activeWorkspaceId, activeSessionId, setActiveSession } = useMobileStore();

  const [mode, setMode] = useState<'pty' | 'runs'>('pty');
  const [terminalId, setTerminalId] = useState<string | null>(null);
  const [output, setOutput] = useState('');
  const [cmdInput, setCmdInput] = useState('');
  const [commands, setCommands] = useState<ProjectCommand[]>([]);
  const [runs, setRuns] = useState<RunSnapshot[]>([]);
  const scrollRef = useRef<ScrollView>(null);

  const ensureSessionAndOpenPty = useCallback(async () => {
    if (!activeEnv) return;
    let sid = activeSessionId;
    try {
      if (!sid && activeWorkspaceId) {
        const list = await mobileApi.listSessions(activeEnv, activeWorkspaceId);
        sid = list.sessions[0]?.id ?? (await mobileApi.createSession(activeEnv, activeWorkspaceId)).id;
        setActiveSession(sid);
      }
      if (!sid) return;
      const opened = await mobileApi.openTerminal(activeEnv, sid);
      setTerminalId(opened.terminalId ?? null);
      setOutput(opened.output ?? '');
    } catch (err) {
      setOutput(
        err instanceof Error
          ? `${err.message}\n\n(Tip: enable 'enableTerminals' in Settings → Capabilities on the host.)`
          : 'Could not open PTY shell.',
      );
    }
  }, [activeEnv, activeSessionId, activeWorkspaceId, setActiveSession]);

  useEffect(() => {
    if (mode === 'pty') void ensureSessionAndOpenPty();
  }, [mode, ensureSessionAndOpenPty]);

  useEffect(() => {
    if (!activeEnv || !activeSessionId || !terminalId || mode !== 'pty') return;
    const timer = setInterval(async () => {
      try {
        const snap = await mobileApi.readTerminal(activeEnv, activeSessionId, terminalId);
        setOutput(snap.output ?? '');
      } catch {
        // ignore transient poll errors
      }
    }, 800);
    return () => clearInterval(timer);
  }, [activeEnv, activeSessionId, terminalId, mode]);

  const loadRuns = useCallback(async () => {
    if (!activeEnv || !activeWorkspaceId) return;
    try {
      const [c, r] = await Promise.all([
        mobileApi.listRunCommands(activeEnv, activeWorkspaceId),
        mobileApi.listRuns(activeEnv, activeWorkspaceId),
      ]);
      setCommands(c.commands);
      setRuns(r.runs);
    } catch {
      // ignore
    }
  }, [activeEnv, activeWorkspaceId]);

  useEffect(() => {
    if (mode !== 'runs') return;
    void loadRuns();
    const t = setInterval(() => void loadRuns(), 2000);
    return () => clearInterval(t);
  }, [mode, loadRuns]);

  const handleSendCommand = async (raw?: string) => {
    if (!activeEnv || !activeSessionId) return;
    const toSend = raw ?? cmdInput;
    if (raw === undefined) setCmdInput('');
    try {
      const snap = await mobileApi.sendTerminal(activeEnv, activeSessionId, toSend, terminalId);
      if (snap.terminalId) setTerminalId(snap.terminalId);
      setOutput(snap.output ?? '');
      setTimeout(() => scrollRef.current?.scrollToEnd({ animated: true }), 80);
    } catch (err) {
      Alert.alert('Terminal Error', err instanceof Error ? err.message : 'Failed to send');
    }
  };

  if (!activeEnv) return null;

  return (
    <KeyboardAvoidingView
      style={{ flex: 1, backgroundColor: palette.bg }}
      behavior={Platform.OS === 'ios' ? 'padding' : undefined}
    >
      <View style={[styles.modeBar, { backgroundColor: palette.surface, borderBottomColor: palette.border }]}>
        {(['pty', 'runs'] as const).map((m) => (
          <TouchableOpacity
            key={m}
            onPress={() => setMode(m)}
            style={[
              styles.modeBtn,
              { backgroundColor: mode === m ? palette.card : 'transparent', borderColor: mode === m ? palette.border : 'transparent' },
            ]}
          >
            <Text style={{ color: palette.text, fontWeight: '700', fontSize: 12 }}>
              {m === 'pty' ? 'Interactive Shell (PTY)' : 'Project Runs'}
            </Text>
          </TouchableOpacity>
        ))}
      </View>

      {mode === 'pty' ? (
        <>
          <ScrollView
            ref={scrollRef}
            style={{ flex: 1, backgroundColor: palette.terminalBg }}
            contentContainerStyle={{ padding: 12 }}
          >
            <Text style={{ color: palette.terminalText, fontFamily: 'monospace', fontSize: 11.5, lineHeight: 17 }}>
              {output || 'Shell ready on ' + activeEnv.name + '.'}
            </Text>
          </ScrollView>

          {/* Touch-friendly Mobile Quick-Key Bar */}
          <View style={[styles.quickKeys, { backgroundColor: '#141418', borderTopColor: '#272732' }]}>
            <TouchableOpacity
              onPress={() => activeSessionId && void mobileApi.signalTerminal(activeEnv, activeSessionId, 'SIGINT', terminalId)}
              style={styles.keyChip}
            >
              <Text style={styles.keyText}>Ctrl+C</Text>
            </TouchableOpacity>
            <TouchableOpacity onPress={() => setCmdInput((c) => c + '\t')} style={styles.keyChip}>
              <Text style={styles.keyText}>Tab</Text>
            </TouchableOpacity>
            <TouchableOpacity onPress={() => void handleSendCommand('\u001b')} style={styles.keyChip}>
              <Text style={styles.keyText}>Esc</Text>
            </TouchableOpacity>
            <TouchableOpacity onPress={() => void handleSendCommand('\u0004')} style={styles.keyChip}>
              <Text style={styles.keyText}>Ctrl+D</Text>
            </TouchableOpacity>
            <TouchableOpacity
              onPress={() => {
                if (!activeSessionId) return;
                void mobileApi.clearTerminal(activeEnv, activeSessionId, terminalId);
                setOutput('');
              }}
              style={[styles.keyChip, { marginLeft: 'auto' }]}
            >
              <Text style={styles.keyText}>Clear</Text>
            </TouchableOpacity>
          </View>

          <View style={[styles.inputRow, { backgroundColor: '#0d0d10', borderTopColor: '#272732' }]}>
            <Text style={{ color: '#10b981', fontFamily: 'monospace', fontWeight: '700' }}>$</Text>
            <TextInput
              value={cmdInput}
              onChangeText={setCmdInput}
              onSubmitEditing={() => void handleSendCommand()}
              placeholder="Run command on remote machine…"
              placeholderTextColor="#71717a"
              autoCapitalize="none"
              autoCorrect={false}
              style={styles.termInput}
            />
            <TouchableOpacity onPress={() => void handleSendCommand()} style={styles.enterBtn}>
              <Text style={{ color: '#fff', fontWeight: '700', fontSize: 12 }}>Run</Text>
            </TouchableOpacity>
          </View>
        </>
      ) : (
        <ScrollView contentContainerStyle={{ padding: 12, gap: 10 }}>
          <Text style={{ color: palette.textMuted, fontSize: 12, fontWeight: '700' }}>DISCOVERED COMMANDS</Text>
          {commands.map((c) => (
            <View
              key={c.id}
              style={[styles.runCard, { backgroundColor: palette.card, borderColor: palette.border }]}
            >
              <View style={{ flex: 1 }}>
                <Text style={{ color: palette.text, fontWeight: '700', fontSize: 13 }}>{c.label}</Text>
                <Text style={{ color: palette.textMuted, fontSize: 11, fontFamily: 'monospace' }}>
                  {c.commandLine}
                </Text>
              </View>
              <TouchableOpacity
                onPress={() => activeWorkspaceId && void mobileApi.startRun(activeEnv, activeWorkspaceId, c.id).then(loadRuns)}
                style={[styles.smallAction, { backgroundColor: palette.primary }]}
              >
                <Text style={{ color: palette.primaryText, fontWeight: '700', fontSize: 12 }}>Start</Text>
              </TouchableOpacity>
            </View>
          ))}

          {runs.length > 0 && (
            <>
              <Text style={{ color: palette.textMuted, fontSize: 12, fontWeight: '700', marginTop: 8 }}>
                ACTIVE &amp; RECENT RUNS
              </Text>
              {runs.map((r) => (
                <View
                  key={r.id}
                  style={[styles.runCard, { backgroundColor: palette.card, borderColor: palette.border, flexDirection: 'column', alignItems: 'stretch' }]}
                >
                  <View style={{ flexDirection: 'row', justifyContent: 'space-between', alignItems: 'center' }}>
                    <Text style={{ color: palette.text, fontWeight: '700', fontSize: 13 }}>
                      {r.label} ({r.running ? 'running' : `exit ${r.exitCode ?? 0}`})
                    </Text>
                    {r.running && (
                      <TouchableOpacity
                        onPress={() => void mobileApi.stopRun(activeEnv, r.id).then(loadRuns)}
                        style={[styles.smallAction, { backgroundColor: palette.danger }]}
                      >
                        <Text style={{ color: '#fff', fontWeight: '700', fontSize: 11 }}>Stop</Text>
                      </TouchableOpacity>
                    )}
                  </View>
                  {Boolean(r.output) && (
                    <Text
                      style={{
                        color: palette.terminalText,
                        backgroundColor: palette.terminalBg,
                        padding: 8,
                        borderRadius: 8,
                        marginTop: 8,
                        fontFamily: 'monospace',
                        fontSize: 10.5,
                      }}
                      numberOfLines={12}
                    >
                      {r.output}
                    </Text>
                  )}
                </View>
              ))}
            </>
          )}
        </ScrollView>
      )}
    </KeyboardAvoidingView>
  );
}

const styles = StyleSheet.create({
  modeBar: { flexDirection: 'row', padding: 8, gap: 6, borderBottomWidth: 1 },
  modeBtn: { flex: 1, paddingVertical: 7, borderRadius: 9, borderWidth: 1, alignItems: 'center' },
  quickKeys: { flexDirection: 'row', paddingHorizontal: 10, paddingVertical: 6, gap: 6, borderTopWidth: 1 },
  keyChip: {
    paddingHorizontal: 9,
    paddingVertical: 4,
    borderRadius: 6,
    backgroundColor: 'rgba(255,255,255,0.09)',
  },
  keyText: { color: '#e4e4e7', fontFamily: 'monospace', fontSize: 11, fontWeight: '600' },
  inputRow: { flexDirection: 'row', alignItems: 'center', padding: 10, gap: 8, borderTopWidth: 1 },
  termInput: { flex: 1, color: '#fff', fontFamily: 'monospace', fontSize: 13, paddingVertical: 6 },
  enterBtn: { backgroundColor: '#2563eb', paddingHorizontal: 13, paddingVertical: 7, borderRadius: 8 },
  runCard: {
    flexDirection: 'row',
    alignItems: 'center',
    justifyContent: 'space-between',
    padding: 12,
    borderRadius: 12,
    borderWidth: 1,
    gap: 8,
  },
  smallAction: { paddingHorizontal: 12, paddingVertical: 6, borderRadius: 8 },
});
