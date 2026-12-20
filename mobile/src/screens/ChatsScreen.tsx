import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  ActivityIndicator,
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
import { buildEventsWsUrl, mobileApi } from '../api/client';
import type {
  AskQuestion,
  ContentBlock,
  PendingInteraction,
  SessionSnapshot,
  SessionSummary,
  Workspace,
} from '../api/types';
import { useMobileStore } from '../store/useMobileStore';
import { getToolDisplayName, getToolDisplaySummary } from '../toolDisplay';

function extractText(blocks?: ContentBlock[] | null): string {
  if (!blocks) return '';
  return blocks
    .filter((b): b is { type: 'text'; text: string } => b.type === 'text')
    .map((b) => b.text)
    .join('\n')
    .trim();
}

export function ChatsScreen() {
  const {
    palette,
    activeEnv,
    activeWorkspaceId,
    activeSessionId,
    setActiveWorkspace,
    setActiveSession,
  } = useMobileStore();

  const [workspaces, setWorkspaces] = useState<Workspace[]>([]);
  const [sessions, setSessions] = useState<SessionSummary[]>([]);
  const [snapshot, setSnapshot] = useState<SessionSnapshot | null>(null);
  const [prompt, setPrompt] = useState('');
  const [sending, setSending] = useState(false);
  const [questionDrafts, setQuestionDrafts] = useState<Record<string, Record<string, string[]>>>({});
  const [otherChoices, setOtherChoices] = useState<Record<string, Record<string, boolean>>>({});
  const [otherTexts, setOtherTexts] = useState<Record<string, Record<string, string>>>({});
  const scrollRef = useRef<ScrollView>(null);

  const loadWorkspacesAndSessions = useCallback(async () => {
    if (!activeEnv) return;
    try {
      const wsRes = await mobileApi.listWorkspaces(activeEnv);
      setWorkspaces(wsRes.workspaces);
      const chosenWs =
        (activeWorkspaceId && wsRes.workspaces.some((w) => w.id === activeWorkspaceId)
          ? activeWorkspaceId
          : wsRes.defaultWorkspaceId ?? wsRes.workspaces[0]?.id) ?? null;
      if (chosenWs && chosenWs !== activeWorkspaceId) setActiveWorkspace(chosenWs);

      const sessRes = await mobileApi.listSessions(activeEnv, chosenWs ?? undefined);
      setSessions(sessRes.sessions.filter((s) => !s.archived).sort((a, b) => b.updatedAt - a.updatedAt));
    } catch {
      // surfaced when user acts
    }
  }, [activeEnv, activeWorkspaceId, setActiveWorkspace]);

  const loadSnapshot = useCallback(async () => {
    if (!activeEnv || !activeSessionId) {
      setSnapshot(null);
      return;
    }
    try {
      const snap = await mobileApi.getSession(activeEnv, activeSessionId);
      setSnapshot(snap);
    } catch {
      setSnapshot(null);
    }
  }, [activeEnv, activeSessionId]);

  useEffect(() => {
    void loadWorkspacesAndSessions();
  }, [loadWorkspacesAndSessions]);

  useEffect(() => {
    void loadSnapshot();
  }, [loadSnapshot]);

  // Real-time WebSocket stream for active session
  useEffect(() => {
    if (!activeEnv || !activeSessionId) return;
    let closed = false;
    let ws: WebSocket | null = null;
    let debounceTimer: ReturnType<typeof setTimeout> | null = null;

    const scheduleRefresh = () => {
      if (debounceTimer) return;
      debounceTimer = setTimeout(() => {
        debounceTimer = null;
        void loadSnapshot();
      }, 180);
    };

    try {
      ws = new WebSocket(buildEventsWsUrl(activeEnv, activeSessionId));
      ws.onmessage = () => scheduleRefresh();
    } catch {
      // fallback polling below
    }

    const pollTimer = setInterval(() => void loadSnapshot(), 3500);
    return () => {
      closed = true;
      clearInterval(pollTimer);
      if (debounceTimer) clearTimeout(debounceTimer);
      try {
        if (!closed) ws?.close();
        else ws?.close();
      } catch {}
    };
  }, [activeEnv, activeSessionId, loadSnapshot]);

  const handleNewChat = async () => {
    if (!activeEnv || !activeWorkspaceId) {
      Alert.alert('No Workspace', 'Add or select a remote workspace folder in the Files tab first.');
      return;
    }
    try {
      const created = await mobileApi.createSession(activeEnv, activeWorkspaceId);
      await loadWorkspacesAndSessions();
      setActiveSession(created.id);
    } catch (err) {
      Alert.alert('Error', err instanceof Error ? err.message : 'Could not create chat');
    }
  };

  const handleSend = async () => {
    if (!activeEnv || !activeSessionId || !prompt.trim() || sending) return;
    const text = prompt.trim();
    setPrompt('');
    setSending(true);
    try {
      await mobileApi.promptSession(activeEnv, activeSessionId, text);
      await loadSnapshot();
      setTimeout(() => scrollRef.current?.scrollToEnd({ animated: true }), 120);
    } catch (err) {
      setPrompt(text);
      Alert.alert('Send Failed', err instanceof Error ? err.message : 'Could not send prompt');
    } finally {
      setSending(false);
    }
  };

  const handleApproval = async (id: string, decision: 'allowed' | 'rejected' | 'cancelled') => {
    if (!activeEnv) return;
    try {
      await mobileApi.answerInteraction(activeEnv, id, decision);
      await loadSnapshot();
    } catch (err) {
      Alert.alert('Error', err instanceof Error ? err.message : 'Could not submit approval');
    }
  };

  const toggleQuestionChoice = (interactionId: string, q: AskQuestion, optionLabel: string) => {
    setQuestionDrafts((prev) => {
      const forInt = prev[interactionId] ?? {};
      const cur = forInt[q.id] ?? [];
      const next = q.multiSelect
        ? cur.includes(optionLabel)
          ? cur.filter((x) => x !== optionLabel)
          : [...cur, optionLabel]
        : [optionLabel];
      return { ...prev, [interactionId]: { ...forInt, [q.id]: next } };
    });
    if (!q.multiSelect) {
      setOtherChoices((prev) => {
        const forInt = prev[interactionId];
        if (!forInt?.[q.id]) return prev;
        return { ...prev, [interactionId]: { ...forInt, [q.id]: false } };
      });
    }
  };

  const toggleQuestionOther = (interactionId: string, q: AskQuestion) => {
    const next = !otherChoices[interactionId]?.[q.id];
    setOtherChoices((prev) => ({
      ...prev,
      [interactionId]: { ...(prev[interactionId] ?? {}), [q.id]: next },
    }));
    if (next && !q.multiSelect) {
      setQuestionDrafts((prev) => ({
        ...prev,
        [interactionId]: { ...(prev[interactionId] ?? {}), [q.id]: [] },
      }));
    }
  };

  const setQuestionOtherText = (interactionId: string, qId: string, text: string) => {
    setOtherTexts((prev) => ({
      ...prev,
      [interactionId]: { ...(prev[interactionId] ?? {}), [qId]: text },
    }));
  };

  const submitQuestionInteraction = async (interaction: PendingInteraction) => {
    if (!activeEnv) return;
    const map = questionDrafts[interaction.id] ?? {};
    const parts: string[] = [];
    for (const q of interaction.questions ?? []) {
      for (const val of map[q.id] ?? []) {
        if (val.trim()) parts.push(`${q.id}=${val}`);
      }
      const own = otherTexts[interaction.id]?.[q.id]?.trim();
      if (own && (!q.options?.length || otherChoices[interaction.id]?.[q.id])) {
        parts.push(`${q.id}=${own}`);
      }
    }
    if (parts.length === 0) return;
    try {
      await mobileApi.answerInteraction(activeEnv, interaction.id, parts.join('\u0001'));
      await loadSnapshot();
    } catch (err) {
      Alert.alert('Error', err instanceof Error ? err.message : 'Failed to answer question');
    }
  };

  if (!activeEnv) return null;

  // Session list view when no chat is open
  if (!activeSessionId) {
    return (
      <ScrollView style={{ flex: 1, backgroundColor: palette.bg }} contentContainerStyle={{ padding: 14, gap: 12 }}>
        {/* Workspace selector chips */}
        <ScrollView horizontal showsHorizontalScrollIndicator={false} contentContainerStyle={{ gap: 8 }}>
          {workspaces.map((ws) => (
            <TouchableOpacity
              key={ws.id}
              onPress={() => setActiveWorkspace(ws.id)}
              style={[
                styles.wsChip,
                {
                  backgroundColor: ws.id === activeWorkspaceId ? palette.primary : palette.card,
                  borderColor: palette.border,
                },
              ]}
            >
              <Text
                style={{
                  color: ws.id === activeWorkspaceId ? palette.primaryText : palette.text,
                  fontSize: 12,
                  fontWeight: '600',
                }}
              >
                {ws.name}
              </Text>
            </TouchableOpacity>
          ))}
        </ScrollView>

        <TouchableOpacity
          onPress={() => void handleNewChat()}
          style={[styles.newChatBtn, { backgroundColor: palette.primary }]}
        >
          <Text style={{ color: palette.primaryText, fontWeight: '700', fontSize: 14 }}>+ New Chat</Text>
        </TouchableOpacity>

        {sessions.length === 0 ? (
          <Text style={{ color: palette.textMuted, textAlign: 'center', marginTop: 24, fontSize: 13 }}>
            No chats in this workspace yet.
          </Text>
        ) : (
          sessions.map((s) => (
            <TouchableOpacity
              key={s.id}
              onPress={() => setActiveSession(s.id)}
              style={[styles.sessionCard, { backgroundColor: palette.card, borderColor: palette.border }]}
            >
              <View style={{ flexDirection: 'row', alignItems: 'center', gap: 8 }}>
                {s.running && (
                  <View style={{ width: 8, height: 8, borderRadius: 4, backgroundColor: palette.accent }} />
                )}
                <Text style={{ color: palette.text, fontWeight: '600', fontSize: 14, flex: 1 }} numberOfLines={1}>
                  {s.title}
                </Text>
              </View>
            </TouchableOpacity>
          ))
        )}
      </ScrollView>
    );
  }

  return (
    <KeyboardAvoidingView
      style={{ flex: 1, backgroundColor: palette.bg }}
      behavior={Platform.OS === 'ios' ? 'padding' : undefined}
    >
      {/* Active Session Subheader */}
      <View style={[styles.subHeader, { backgroundColor: palette.surface, borderBottomColor: palette.border }]}>
        <TouchableOpacity onPress={() => setActiveSession(null)} style={{ paddingVertical: 4, paddingRight: 10 }}>
          <Text style={{ color: palette.accent, fontWeight: '600', fontSize: 13 }}>← Chats</Text>
        </TouchableOpacity>
        <Text style={{ color: palette.text, fontWeight: '600', fontSize: 13, flex: 1 }} numberOfLines={1}>
          {snapshot?.title ?? 'Loading…'}
        </Text>
        {snapshot?.running && (
          <TouchableOpacity
            onPress={() => void mobileApi.cancelSession(activeEnv, activeSessionId)}
            style={[styles.stopBtn, { borderColor: palette.danger }]}
          >
            <Text style={{ color: palette.danger, fontSize: 11, fontWeight: '700' }}>Stop</Text>
          </TouchableOpacity>
        )}
      </View>

      {/* Transcript */}
      <ScrollView ref={scrollRef} style={{ flex: 1 }} contentContainerStyle={{ padding: 12, gap: 10 }}>
        {!snapshot ? (
          <ActivityIndicator style={{ marginTop: 24 }} color={palette.accent} />
        ) : (
          snapshot.nodes.map((node) => {
            if (node.kind === 'user') {
              const txt = extractText(node.message?.content ?? node.blocks);
              if (!txt) return null;
              return (
                <View key={node.key} style={[styles.userBubble, { backgroundColor: palette.accent }]}>
                  <Text style={{ color: '#fff', fontSize: 14, lineHeight: 20 }}>{txt}</Text>
                </View>
              );
            }
            if (node.kind === 'assistant') {
              const txt = extractText(node.blocks ?? node.message?.content);
              if (!txt) return null;
              return (
                <View
                  key={node.key}
                  style={[styles.assistantBubble, { backgroundColor: palette.card, borderColor: palette.border }]}
                >
                  <Text style={{ color: palette.text, fontSize: 14, lineHeight: 20 }}>{txt}</Text>
                </View>
              );
            }
            if (node.kind === 'tool') {
              const toolName = getToolDisplayName(node.toolName);
              const toolSummary = getToolDisplaySummary(node);
              return (
                <View
                  key={node.key}
                  style={[styles.toolCard, { backgroundColor: palette.surface, borderColor: palette.border }]}
                >
                  <Text style={{ color: palette.text, fontSize: 12, fontWeight: '600' }}>
                    ⚙ {toolName}{toolSummary ? ` · ${toolSummary}` : ''}{' '}
                    <Text style={{ color: palette.textMuted }}>({node.toolStatus ?? 'done'})</Text>
                  </Text>
                  {node.callView?.path && (
                    <Text style={{ color: palette.textMuted, fontSize: 11, marginTop: 2 }} numberOfLines={1}>
                      {node.callView.path}
                    </Text>
                  )}
                </View>
              );
            }
            return null;
          })
        )}

        {/* Inline Approvals & Questions */}
        {snapshot?.pendingInteractions.map((inter) =>
          inter.kind === 'approval' ? (
            <View
              key={inter.id}
              style={[styles.interactionCard, { backgroundColor: palette.card, borderColor: palette.warning }]}
            >
              <Text style={{ color: palette.warning, fontWeight: '700', fontSize: 12 }}>
                APPROVAL REQUIRED · {getToolDisplayName(inter.toolName)}
              </Text>
              {inter.reason && <Text style={{ color: palette.text, fontSize: 13 }}>{inter.reason}</Text>}
              <View style={{ flexDirection: 'row', gap: 8, marginTop: 4 }}>
                <TouchableOpacity
                  onPress={() => void handleApproval(inter.id, 'allowed')}
                  style={[styles.actionBtn, { backgroundColor: palette.success }]}
                >
                  <Text style={{ color: '#fff', fontWeight: '700', fontSize: 12 }}>Allow once</Text>
                </TouchableOpacity>
                <TouchableOpacity
                  onPress={() => void handleApproval(inter.id, 'rejected')}
                  style={[styles.actionBtn, { backgroundColor: palette.danger }]}
                >
                  <Text style={{ color: '#fff', fontWeight: '700', fontSize: 12 }}>Reject</Text>
                </TouchableOpacity>
              </View>
            </View>
          ) : (
            <View
              key={inter.id}
              style={[styles.interactionCard, { backgroundColor: palette.card, borderColor: palette.accent }]}
            >
              <Text style={{ color: palette.accent, fontWeight: '700', fontSize: 12 }}>AGENT QUESTION</Text>
              {(inter.questions ?? []).map((q) => {
                const chosen = questionDrafts[inter.id]?.[q.id] ?? [];
                const otherActive = Boolean(otherChoices[inter.id]?.[q.id]);
                return (
                  <View key={q.id} style={{ gap: 6 }}>
                    <Text style={{ color: palette.text, fontWeight: '600', fontSize: 13 }}>{q.question}</Text>
                    {(q.options ?? []).map((opt) => {
                      const active = chosen.includes(opt.label);
                      return (
                        <TouchableOpacity
                          key={opt.label}
                          onPress={() => toggleQuestionChoice(inter.id, q, opt.label)}
                          style={[
                            styles.optionBtn,
                            {
                              borderColor: active ? palette.accent : palette.border,
                              backgroundColor: palette.surface,
                            },
                          ]}
                        >
                          <Text style={{ color: palette.text, fontSize: 12 }}>{opt.label}</Text>
                        </TouchableOpacity>
                      );
                    })}
                    {!!q.options?.length && (
                      <TouchableOpacity
                        onPress={() => toggleQuestionOther(inter.id, q)}
                        style={[
                          styles.optionBtn,
                          {
                            borderColor: otherActive ? palette.accent : palette.border,
                            backgroundColor: palette.surface,
                          },
                        ]}
                      >
                        <Text style={{ color: palette.text, fontSize: 12 }}>Other</Text>
                      </TouchableOpacity>
                    )}
                    {(!q.options?.length || otherActive) && (
                      <TextInput
                        value={otherTexts[inter.id]?.[q.id] ?? ''}
                        onChangeText={(text) => setQuestionOtherText(inter.id, q.id, text)}
                        placeholder="Write your own answer…"
                        placeholderTextColor={palette.textMuted}
                        multiline
                        style={[
                          styles.questionOtherInput,
                          {
                            color: palette.text,
                            backgroundColor: palette.surface,
                            borderColor: palette.border,
                          },
                        ]}
                      />
                    )}
                  </View>
                );
              })}
              <TouchableOpacity
                onPress={() => void submitQuestionInteraction(inter)}
                style={[styles.actionBtn, { backgroundColor: palette.primary, alignSelf: 'flex-start' }]}
              >
                <Text style={{ color: palette.primaryText, fontWeight: '700', fontSize: 12 }}>Submit Answer</Text>
              </TouchableOpacity>
            </View>
          ),
        )}
      </ScrollView>

      {/* Composer */}
      <View style={[styles.composer, { backgroundColor: palette.surface, borderTopColor: palette.border }]}>
        <TextInput
          value={prompt}
          onChangeText={setPrompt}
          placeholder="Message agent…"
          placeholderTextColor={palette.textMuted}
          multiline
          style={[styles.composerInput, { color: palette.text, backgroundColor: palette.card, borderColor: palette.border }]}
        />
        <TouchableOpacity
          disabled={sending || !prompt.trim()}
          onPress={() => void handleSend()}
          style={[styles.sendBtn, { backgroundColor: palette.primary, opacity: prompt.trim() ? 1 : 0.45 }]}
        >
          <Text style={{ color: palette.primaryText, fontWeight: '700', fontSize: 13 }}>Send</Text>
        </TouchableOpacity>
      </View>
    </KeyboardAvoidingView>
  );
}

const styles = StyleSheet.create({
  wsChip: { paddingHorizontal: 12, paddingVertical: 7, borderRadius: 20, borderWidth: 1 },
  newChatBtn: { paddingVertical: 12, borderRadius: 11, alignItems: 'center' },
  sessionCard: { padding: 13, borderRadius: 12, borderWidth: 1 },
  subHeader: {
    flexDirection: 'row',
    alignItems: 'center',
    paddingHorizontal: 12,
    paddingVertical: 9,
    borderBottomWidth: 1,
    gap: 6,
  },
  stopBtn: { paddingHorizontal: 10, paddingVertical: 4, borderRadius: 7, borderWidth: 1 },
  userBubble: { alignSelf: 'flex-end', maxWidth: '85%', padding: 11, borderRadius: 14 },
  assistantBubble: { alignSelf: 'flex-start', maxWidth: '94%', padding: 12, borderRadius: 14, borderWidth: 1 },
  toolCard: { padding: 9, borderRadius: 10, borderWidth: 1 },
  interactionCard: { padding: 12, borderRadius: 13, borderWidth: 1.5, gap: 8 },
  actionBtn: { paddingHorizontal: 14, paddingVertical: 8, borderRadius: 8 },
  optionBtn: { padding: 9, borderRadius: 8, borderWidth: 1 },
  questionOtherInput: {
    minHeight: 64,
    borderWidth: 1,
    borderRadius: 8,
    paddingHorizontal: 9,
    paddingVertical: 8,
    fontSize: 12,
    textAlignVertical: 'top',
  },
  composer: {
    flexDirection: 'row',
    alignItems: 'flex-end',
    padding: 10,
    gap: 8,
    borderTopWidth: 1,
  },
  composerInput: {
    flex: 1,
    maxHeight: 110,
    borderWidth: 1,
    borderRadius: 12,
    paddingHorizontal: 12,
    paddingVertical: 9,
    fontSize: 14,
  },
  sendBtn: { paddingHorizontal: 15, paddingVertical: 10, borderRadius: 11 },
});
