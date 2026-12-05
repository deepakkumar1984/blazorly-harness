import React, { useRef } from 'react';
import { Modal, StyleSheet, Text, TouchableOpacity, View } from 'react-native';
import { CameraView, useCameraPermissions } from 'expo-camera';
import type { MobilePalette } from '../theme';

interface QrScannerModalProps {
  visible: boolean;
  palette: MobilePalette;
  onClose: () => void;
  onScanned: (data: string) => void;
}

export function QrScannerModal({ visible, palette, onClose, onScanned }: QrScannerModalProps) {
  const [permission, requestPermission] = useCameraPermissions();
  const lockedRef = useRef(false);

  if (!visible) {
    lockedRef.current = false;
    return null;
  }

  return (
    <Modal visible={visible} animationType="slide" onRequestClose={onClose}>
      <View style={[styles.container, { backgroundColor: palette.bg }]}>
        <View style={[styles.header, { borderBottomColor: palette.border }]}>
          <Text style={[styles.title, { color: palette.text }]}>Scan Blazorly QR Code</Text>
          <TouchableOpacity onPress={onClose} style={[styles.closeBtn, { borderColor: palette.border }]}>
            <Text style={{ color: palette.text, fontWeight: '600', fontSize: 13 }}>Close</Text>
          </TouchableOpacity>
        </View>

        {!permission?.granted ? (
          <View style={styles.permissionBox}>
            <Text style={[styles.permissionText, { color: palette.textMuted }]}>
              Camera access is required to scan the QR code from `blazorly pair` or Desktop Settings.
            </Text>
            <TouchableOpacity
              onPress={() => void requestPermission()}
              style={[styles.primaryBtn, { backgroundColor: palette.primary }]}
            >
              <Text style={{ color: palette.primaryText, fontWeight: '600' }}>Grant Camera Access</Text>
            </TouchableOpacity>
          </View>
        ) : (
          <View style={styles.cameraWrap}>
            <CameraView
              style={StyleSheet.absoluteFillObject}
              barcodeScannerSettings={{ barcodeTypes: ['qr'] }}
              onBarcodeScanned={(res) => {
                if (lockedRef.current || !res.data) return;
                lockedRef.current = true;
                onScanned(res.data);
              }}
            />
            <View style={styles.reticle} />
            <Text style={styles.hint}>
              Point at the QR code shown by `blazorly pair` or Settings → Sharing &amp; Remote
            </Text>
          </View>
        )}
      </View>
    </Modal>
  );
}

const styles = StyleSheet.create({
  container: { flex: 1 },
  header: {
    flexDirection: 'row',
    alignItems: 'center',
    justifyContent: 'space-between',
    paddingHorizontal: 16,
    paddingTop: 52,
    paddingBottom: 14,
    borderBottomWidth: 1,
  },
  title: { fontSize: 16, fontWeight: '700' },
  closeBtn: { paddingHorizontal: 12, paddingVertical: 6, borderRadius: 8, borderWidth: 1 },
  permissionBox: { flex: 1, alignItems: 'center', justifyContent: 'center', padding: 28, gap: 16 },
  permissionText: { textAlign: 'center', fontSize: 14, lineHeight: 20 },
  primaryBtn: { paddingHorizontal: 18, paddingVertical: 11, borderRadius: 10 },
  cameraWrap: { flex: 1, alignItems: 'center', justifyContent: 'center' },
  reticle: {
    width: 240,
    height: 240,
    borderRadius: 20,
    borderWidth: 2,
    borderColor: '#ffffff',
  },
  hint: {
    marginTop: 24,
    color: '#ffffff',
    backgroundColor: 'rgba(0,0,0,0.65)',
    paddingHorizontal: 14,
    paddingVertical: 8,
    borderRadius: 10,
    fontSize: 12,
    overflow: 'hidden',
  },
});
