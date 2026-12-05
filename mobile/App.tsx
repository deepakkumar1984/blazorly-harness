import React, { useState } from 'react';
import { ActivityIndicator, StyleSheet, Text, TouchableOpacity, View } from 'react-native';
import { StatusBar } from 'expo-status-bar';
import { SafeAreaProvider, SafeAreaView } from 'react-native-safe-area-context';
import { ChatsScreen } from './src/screens/ChatsScreen';
import { FilesAndGitScreen } from './src/screens/FilesAndGitScreen';
import { MachinesScreen } from './src/screens/MachinesScreen';
import { ServicesScreen } from './src/screens/ServicesScreen';
import { TerminalScreen } from './src/screens/TerminalScreen';
import { MobileStoreProvider, useMobileStore } from './src/store/useMobileStore';

type TabKey = 'chats' | 'files' | 'terminal' | 'services' | 'machines';

const TABS: { key: TabKey; label: string }[] = [
  { key: 'chats', label: 'Chats' },
  { key: 'files', label: 'Files' },
  { key: 'terminal', label: 'Terminal' },
  { key: 'services', label: 'Services' },
  { key: 'machines', label: 'Machines' },
];

function MainShell() {
  const { hydrated, palette, themeMode, activeEnv } = useMobileStore();
  const [tab, setTab] = useState<TabKey>('chats');

  if (!hydrated) {
    return (
      <View style={[styles.center, { backgroundColor: palette.bg }]}>
        <ActivityIndicator color={palette.accent} />
      </View>
    );
  }

  const effectiveTab: TabKey = activeEnv ? tab : 'machines';

  return (
    <SafeAreaView style={{ flex: 1, backgroundColor: palette.surface }} edges={['top', 'bottom']}>
      <StatusBar style={themeMode === 'dark' ? 'light' : 'dark'} />

      {/* Top Machine Bar */}
      <View style={[styles.header, { backgroundColor: palette.surface, borderBottomColor: palette.border }]}>
        <Text style={[styles.brand, { color: palette.text }]}>Blazorly</Text>
        <TouchableOpacity
          onPress={() => setTab('machines')}
          style={[styles.machineChip, { backgroundColor: palette.card, borderColor: palette.border }]}
        >
          <View
            style={{
              width: 7,
              height: 7,
              borderRadius: 4,
              backgroundColor: activeEnv ? palette.success : palette.warning,
            }}
          />
          <Text style={{ color: palette.text, fontSize: 12, fontWeight: '600' }} numberOfLines={1}>
            {activeEnv ? activeEnv.name : 'Connect Machine…'}
          </Text>
        </TouchableOpacity>
      </View>

      {/* Active Screen */}
      <View style={{ flex: 1, backgroundColor: palette.bg }}>
        {effectiveTab === 'chats' && <ChatsScreen />}
        {effectiveTab === 'files' && <FilesAndGitScreen />}
        {effectiveTab === 'terminal' && <TerminalScreen />}
        {effectiveTab === 'services' && <ServicesScreen />}
        {effectiveTab === 'machines' && <MachinesScreen onConnected={() => setTab('chats')} />}
      </View>

      {/* Bottom Tab Bar */}
      <View style={[styles.bottomBar, { backgroundColor: palette.surface, borderTopColor: palette.border }]}>
        {TABS.map((item) => {
          const active = effectiveTab === item.key;
          const disabled = !activeEnv && item.key !== 'machines';
          return (
            <TouchableOpacity
              key={item.key}
              disabled={disabled}
              onPress={() => setTab(item.key)}
              style={[styles.tabItem, { opacity: disabled ? 0.35 : 1 }]}
            >
              <Text
                style={{
                  color: active ? palette.text : palette.textMuted,
                  fontWeight: active ? '800' : '500',
                  fontSize: 12,
                }}
              >
                {item.label}
              </Text>
            </TouchableOpacity>
          );
        })}
      </View>
    </SafeAreaView>
  );
}

export default function App() {
  return (
    <SafeAreaProvider>
      <MobileStoreProvider>
        <MainShell />
      </MobileStoreProvider>
    </SafeAreaProvider>
  );
}

const styles = StyleSheet.create({
  center: { flex: 1, alignItems: 'center', justifyContent: 'center' },
  header: {
    flexDirection: 'row',
    alignItems: 'center',
    justifyContent: 'space-between',
    paddingHorizontal: 14,
    paddingVertical: 10,
    borderBottomWidth: 1,
  },
  brand: { fontSize: 16, fontWeight: '800', letterSpacing: -0.3 },
  machineChip: {
    flexDirection: 'row',
    alignItems: 'center',
    gap: 6,
    maxWidth: 210,
    paddingHorizontal: 10,
    paddingVertical: 6,
    borderRadius: 20,
    borderWidth: 1,
  },
  bottomBar: {
    flexDirection: 'row',
    borderTopWidth: 1,
    paddingVertical: 10,
  },
  tabItem: { flex: 1, alignItems: 'center', justifyContent: 'center', paddingVertical: 4 },
});
