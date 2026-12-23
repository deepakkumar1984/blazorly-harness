import React, { useEffect, useState } from 'react';
import {
  ActivityIndicator,
  Alert,
  Platform,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  TouchableOpacity,
  View,
} from 'react-native';
import { mobileApi, parseScannedQrPayload } from '../api/client';
import { QrScannerModal } from '../components/QrScannerModal';
import { useMobileStore } from '../store/useMobileStore';

export function MachinesScreen({ onConnected }: { onConnected?: () => void }) {
  const {
    palette,
    themeMode,
    toggleTheme,
    environments,
    activeEnv,
    relayAccount,
    selectEnvironment,
    upsertEnvironment,
    removeEnvironment,
    setRelayAccount,
    mergeRelayEnvironments,
  } = useMobileStore();

  const [scannerOpen, setScannerOpen] = useState(false);
  const [syncing, setSyncing] = useState(false);

  // Relay sign-in
  const [relayMode, setRelayMode] = useState<'login' | 'register'>('login');
  const [relayUrl, setRelayUrl] = useState(relayAccount?.relayUrl ?? '');
  const [email, setEmail] = useState(relayAccount?.email ?? '');
  const [password, setPassword] = useState('');
  const [relayBusy, setRelayBusy] = useState(false);

  // Direct pair / approval
  const [hostUrl, setHostUrl] = useState('');
  const [directMethod, setDirectMethod] = useState<'code' | 'approve' | 'token'>('code');
  const [secretInput, setSecretInput] = useState('');
  const [deviceName, setDeviceName] = useState(Platform.OS === 'ios' ? 'iPhone' : 'Android');
  const [directBusy, setDirectBusy] = useState(false);
  const [approvalPending, setApprovalPending] = useState<{
    baseUrl: string;
    requestId: string;
    userCode: string;
    pollSecret: string;
  } | null>(null);

  const handleSyncRelay = async () => {
    if (!relayAccount) return;
    setSyncing(true);
    try {
      const res = await mobileApi.relayEnvironments(relayAccount.relayUrl, relayAccount.token);
      mergeRelayEnvironments(res.environments, relayAccount.token);
    } catch (err) {
      Alert.alert('Sync failed', err instanceof Error ? err.message : 'Could not reach relay');
    } finally {
      setSyncing(false);
    }
  };

  useEffect(() => {
    if (relayAccount) void handleSyncRelay();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // Poll 6-digit approval code
  useEffect(() => {
    if (!approvalPending) return;
    let stopped = false;
    const timer = setInterval(async () => {
      if (stopped) return;
      try {
        const res = await mobileApi.pollApproval(approvalPending.baseUrl, {
          requestId: approvalPending.requestId,
          pollSecret: approvalPending.pollSecret,
        });
        if (res.status === 'approved' && res.token) {
          stopped = true;
          setApprovalPending(null);
          upsertEnvironment(
            {
              id: `direct:${res.environmentId}`,
              name: res.machineName,
              baseUrl: approvalPending.baseUrl,
              token: res.token,
              via: 'direct',
              platform: res.platform,
              version: res.version,
              online: true,
            },
            true,
          );
          onConnected?.();
        } else if (res.status === 'denied' || res.status === 'expired') {
          stopped = true;
          setApprovalPending(null);
          Alert.alert('Approval ended', `Request was ${res.status}.`);
        }
      } catch {
        // retry
      }
    }, 2000);
    return () => {
      stopped = true;
      clearInterval(timer);
    };
  }, [approvalPending, upsertEnvironment, onConnected]);

  const handleRelayLogin = async () => {
    if (!relayUrl.trim() || !email.trim() || !password) return;
    setRelayBusy(true);
    try {
      let cleanRelay = relayUrl.trim().replace(/\/+$/, '');
      if (!/^https?:\/\//i.test(cleanRelay)) cleanRelay = `https://${cleanRelay}`;
      const auth = await mobileApi.relayAuth(cleanRelay, {
        email: email.trim(),
        password,
        mode: relayMode,
      });
      setRelayAccount({
        relayUrl: cleanRelay,
        token: auth.token,
        email: auth.account.email,
        displayName: auth.account.displayName,
      });
      const envs = await mobileApi.relayEnvironments(cleanRelay, auth.token);
      mergeRelayEnvironments(envs.environments, auth.token);
      setPassword('');
      if (envs.environments.length > 0) onConnected?.();
    } catch (err) {
      Alert.alert('Relay Auth Error', err instanceof Error ? err.message : 'Failed to sign in');
    } finally {
      setRelayBusy(false);
    }
  };

  const handleQrScanned = async (raw: string) => {
    setScannerOpen(false);
    const parsed = parseScannedQrPayload(raw);
    if (!parsed || (!parsed.pairingCode && !parsed.token)) {
      Alert.alert('Invalid QR Code', 'Scan a QR code from `blazorly pair` or Settings → Sharing & Remote.');
      return;
    }
    setDirectBusy(true);
    try {
      const unlocked = await mobileApi.unlockHost(parsed.baseUrl, {
        pairingCode: parsed.pairingCode,
        token: parsed.token,
        deviceName: deviceName.trim() || 'Blazorly Mobile',
        platform: Platform.OS,
      });
      if (!unlocked || typeof unlocked.environmentId !== 'string' || typeof unlocked.token !== 'string') {
        throw new Error('That URL did not return a Blazorly pairing response. Check that it points to the Blazorly host.');
      }
      upsertEnvironment(
        {
          id: `direct:${unlocked.environmentId}`,
          name: unlocked.machineName || parsed.name || parsed.baseUrl,
          baseUrl: parsed.baseUrl,
          token: unlocked.token,
          via: 'direct',
          platform: unlocked.platform,
          version: unlocked.version,
          online: true,
        },
        true,
      );
      onConnected?.();
    } catch (err) {
      Alert.alert('Pairing Failed', err instanceof Error ? err.message : 'Could not pair');
    } finally {
      setDirectBusy(false);
    }
  };

  const handleDirectConnect = async () => {
    if (!hostUrl.trim()) return;
    const target = parseScannedQrPayload(hostUrl);
    if (!target) {
      Alert.alert('Invalid Host URL', 'Enter a host URL like http://192.168.1.20:5080, or paste a complete pairing link.');
      return;
    }
    const cleanBase = target.baseUrl;

    let credential = secretInput.trim();
    let useToken = directMethod === 'token';
    if (!credential && target.pairingCode) {
      credential = target.pairingCode;
      useToken = false;
    } else if (!credential && target.token) {
      credential = target.token;
      useToken = true;
    }
    if (directMethod !== 'approve' && !credential) {
      Alert.alert(
        'Missing Credential',
        directMethod === 'code'
          ? 'Enter the 6-digit code, or paste a complete pairing link.'
          : 'Paste the access token, or paste a complete pairing link.',
      );
      return;
    }

    setDirectBusy(true);
    try {
      if (directMethod === 'approve') {
        const started = await mobileApi.requestApproval(cleanBase, {
          deviceName: deviceName.trim() || 'Blazorly Mobile',
          platform: Platform.OS,
        });
        setApprovalPending({
          baseUrl: cleanBase,
          requestId: started.requestId,
          userCode: started.userCode,
          pollSecret: started.pollSecret,
        });
        return;
      }

      const unlocked = await mobileApi.unlockHost(cleanBase, {
        pairingCode: useToken ? undefined : credential,
        token: useToken ? credential : undefined,
        deviceName: deviceName.trim() || 'Blazorly Mobile',
        platform: Platform.OS,
      });
      upsertEnvironment(
        {
          id: `direct:${unlocked.environmentId}`,
          name: unlocked.machineName || target.name || target.baseUrl,
          baseUrl: cleanBase,
          token: unlocked.token,
          via: 'direct',
          platform: unlocked.platform,
          version: unlocked.version,
          online: true,
        },
        true,
      );
      setSecretInput('');
      onConnected?.();
    } catch (err) {
      Alert.alert('Connection Failed', err instanceof Error ? err.message : 'Could not connect');
    } finally {
      setDirectBusy(false);
    }
  };

  return (
    <ScrollView style={{ flex: 1, backgroundColor: palette.bg }} contentContainerStyle={styles.content}>
      {/* Connected / Synced Machines */}
      <View style={[styles.card, { backgroundColor: palette.card, borderColor: palette.border }]}>
        <View style={styles.rowBetween}>
          <Text style={[styles.cardTitle, { color: palette.text }]}>
            Machines ({environments.length})
          </Text>
          <View style={{ flexDirection: 'row', gap: 8 }}>
            {relayAccount && (
              <TouchableOpacity
                onPress={() => void handleSyncRelay()}
                style={[styles.smallBtn, { borderColor: palette.border }]}
              >
                <Text style={{ color: palette.text, fontSize: 12, fontWeight: '600' }}>
                  {syncing ? 'Syncing…' : 'Sync'}
                </Text>
              </TouchableOpacity>
            )}
            <TouchableOpacity
              onPress={toggleTheme}
              style={[styles.smallBtn, { borderColor: palette.border }]}
            >
              <Text style={{ color: palette.textMuted, fontSize: 12 }}>
                {themeMode === 'dark' ? 'Light' : 'Dark'}
              </Text>
            </TouchableOpacity>
          </View>
        </View>

        {environments.length === 0 ? (
          <Text style={{ color: palette.textMuted, fontSize: 13 }}>
            No machines paired yet. Scan a QR code from `blazorly pair` or sign into Blazorly Connect below.
          </Text>
        ) : (
          environments.map((env) => {
            const isSelected = activeEnv?.id === env.id;
            const online = env.via === 'direct' ? true : Boolean(env.online);
            return (
              <TouchableOpacity
                key={env.id}
                onPress={() => {
                  selectEnvironment(env.id);
                  onConnected?.();
                }}
                style={[
                  styles.envRow,
                  {
                    backgroundColor: palette.surface,
                    borderColor: isSelected ? palette.accent : palette.border,
                  },
                ]}
              >
                <View style={{ flex: 1 }}>
                  <View style={{ flexDirection: 'row', alignItems: 'center', gap: 6 }}>
                    <View
                      style={{
                        width: 8,
                        height: 8,
                        borderRadius: 4,
                        backgroundColor: online ? palette.success : palette.textMuted,
                      }}
                    />
                    <Text style={{ color: palette.text, fontWeight: '700', fontSize: 14 }}>{env.name}</Text>
                    <Text style={{ color: palette.textMuted, fontSize: 11 }}>
                      [{env.via}] {env.version ?? ''}
                    </Text>
                  </View>
                  <Text style={{ color: palette.textMuted, fontSize: 11, marginTop: 2 }} numberOfLines={1}>
                    {env.lanUrl || env.baseUrl}
                  </Text>
                </View>

                {env.via === 'direct' && (
                  <TouchableOpacity onPress={() => removeEnvironment(env.id)} style={{ padding: 6 }}>
                    <Text style={{ color: palette.danger, fontSize: 12, fontWeight: '600' }}>Remove</Text>
                  </TouchableOpacity>
                )}
              </TouchableOpacity>
            );
          })
        )}

        <TouchableOpacity
          onPress={() => setScannerOpen(true)}
          style={[styles.primaryBtn, { backgroundColor: palette.primary, marginTop: 4 }]}
        >
          <Text style={{ color: palette.primaryText, fontWeight: '700', fontSize: 14 }}>
            Scan QR Code (`blazorly pair`)
          </Text>
        </TouchableOpacity>
      </View>

      {/* Blazorly Connect Relay Login (T3 Connect Style) */}
      <View style={[styles.card, { backgroundColor: palette.card, borderColor: palette.border }]}>
        <View style={styles.rowBetween}>
          <Text style={[styles.cardTitle, { color: palette.text }]}>Blazorly Connect (Sync)</Text>
          {relayAccount ? (
            <TouchableOpacity onPress={() => setRelayAccount(null)}>
              <Text style={{ color: palette.danger, fontSize: 12, fontWeight: '600' }}>Sign out</Text>
            </TouchableOpacity>
          ) : (
            <TouchableOpacity onPress={() => setRelayMode((m) => (m === 'login' ? 'register' : 'login'))}>
              <Text style={{ color: palette.accent, fontSize: 12, fontWeight: '600' }}>
                {relayMode === 'login' ? 'Create account' : 'Have an account?'}
              </Text>
            </TouchableOpacity>
          )}
        </View>

        {relayAccount ? (
          <Text style={{ color: palette.textMuted, fontSize: 13 }}>
            Signed in as {relayAccount.email} ({relayAccount.relayUrl})
          </Text>
        ) : (
          <>
            <TextInput
              value={relayUrl}
              onChangeText={setRelayUrl}
              placeholder="Relay URL (https://connect.yourdomain.com)"
              placeholderTextColor={palette.textMuted}
              autoCapitalize="none"
              style={[styles.input, { color: palette.text, borderColor: palette.border, backgroundColor: palette.surface }]}
            />
            <TextInput
              value={email}
              onChangeText={setEmail}
              placeholder="Email"
              placeholderTextColor={palette.textMuted}
              autoCapitalize="none"
              keyboardType="email-address"
              style={[styles.input, { color: palette.text, borderColor: palette.border, backgroundColor: palette.surface }]}
            />
            <TextInput
              value={password}
              onChangeText={setPassword}
              placeholder="Password"
              placeholderTextColor={palette.textMuted}
              secureTextEntry
              style={[styles.input, { color: palette.text, borderColor: palette.border, backgroundColor: palette.surface }]}
            />
            <TouchableOpacity
              disabled={relayBusy}
              onPress={() => void handleRelayLogin()}
              style={[styles.primaryBtn, { backgroundColor: palette.accent }]}
            >
              {relayBusy ? (
                <ActivityIndicator color="#fff" />
              ) : (
                <Text style={{ color: '#fff', fontWeight: '700' }}>
                  {relayMode === 'register' ? 'Create Account & Sync' : 'Sign In & Sync Machines'}
                </Text>
              )}
            </TouchableOpacity>
          </>
        )}
      </View>

      {/* Direct Tailscale / LAN Connect */}
      <View style={[styles.card, { backgroundColor: palette.card, borderColor: palette.border }]}>
        <Text style={[styles.cardTitle, { color: palette.text }]}>Direct / Tailscale Pairing</Text>
        <TextInput
          value={deviceName}
          onChangeText={setDeviceName}
          placeholder="This phone's name"
          placeholderTextColor={palette.textMuted}
          style={[styles.input, { color: palette.text, borderColor: palette.border, backgroundColor: palette.surface }]}
        />
        <TextInput
          value={hostUrl}
          onChangeText={setHostUrl}
          placeholder="Host URL or pairing link (http://100.x.y.z:5080)"
          placeholderTextColor={palette.textMuted}
          autoCapitalize="none"
          style={[styles.input, { color: palette.text, borderColor: palette.border, backgroundColor: palette.surface }]}
        />

        <View style={{ flexDirection: 'row', gap: 6 }}>
          {(['code', 'approve', 'token'] as const).map((m) => (
            <TouchableOpacity
              key={m}
              onPress={() => setDirectMethod(m)}
              style={[
                styles.segmentBtn,
                {
                  borderColor: directMethod === m ? palette.accent : palette.border,
                  backgroundColor: palette.surface,
                },
              ]}
            >
              <Text style={{ color: palette.text, fontSize: 12, fontWeight: '600' }}>
                {m === 'code' ? '6-Digit Code' : m === 'approve' ? 'Host Approve' : 'Token'}
              </Text>
            </TouchableOpacity>
          ))}
        </View>

        {directMethod !== 'approve' && (
          <TextInput
            value={secretInput}
            onChangeText={setSecretInput}
            placeholder={directMethod === 'code' ? '842-910' : 'Access token'}
            placeholderTextColor={palette.textMuted}
            autoCapitalize="none"
            secureTextEntry={directMethod === 'token'}
            style={[styles.input, { color: palette.text, borderColor: palette.border, backgroundColor: palette.surface }]}
          />
        )}

        {approvalPending ? (
          <View style={[styles.approvalBox, { borderColor: palette.warning }]}>
            <Text style={{ color: palette.textMuted, fontSize: 12 }}>
              Approve on host UI or run `blazorly devices approve {approvalPending.userCode}`:
            </Text>
            <Text style={{ color: palette.text, fontSize: 26, fontWeight: '800', letterSpacing: 3 }}>
              {approvalPending.userCode}
            </Text>
          </View>
        ) : (
          <TouchableOpacity
            disabled={directBusy}
            onPress={() => void handleDirectConnect()}
            style={[styles.primaryBtn, { backgroundColor: palette.primary }]}
          >
            <Text style={{ color: palette.primaryText, fontWeight: '700' }}>
              {directBusy
                ? 'Connecting…'
                : directMethod === 'approve'
                  ? 'Request 6-Digit Approval'
                  : 'Pair & Connect'}
            </Text>
          </TouchableOpacity>
        )}
      </View>

      <QrScannerModal
        visible={scannerOpen}
        palette={palette}
        onClose={() => setScannerOpen(false)}
        onScanned={(d) => void handleQrScanned(d)}
      />
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  content: { padding: 14, gap: 14, paddingBottom: 40 },
  card: { borderRadius: 16, borderWidth: 1, padding: 14, gap: 10 },
  cardTitle: { fontSize: 15, fontWeight: '700' },
  rowBetween: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between' },
  smallBtn: { paddingHorizontal: 10, paddingVertical: 5, borderRadius: 8, borderWidth: 1 },
  envRow: {
    flexDirection: 'row',
    alignItems: 'center',
    padding: 11,
    borderRadius: 12,
    borderWidth: 1,
  },
  input: {
    borderWidth: 1,
    borderRadius: 10,
    paddingHorizontal: 12,
    paddingVertical: 10,
    fontSize: 14,
  },
  segmentBtn: {
    flex: 1,
    paddingVertical: 8,
    borderRadius: 9,
    borderWidth: 1,
    alignItems: 'center',
  },
  primaryBtn: {
    paddingVertical: 12,
    borderRadius: 11,
    alignItems: 'center',
    justifyContent: 'center',
  },
  approvalBox: {
    borderWidth: 1,
    borderRadius: 12,
    padding: 14,
    alignItems: 'center',
    gap: 6,
  },
});
