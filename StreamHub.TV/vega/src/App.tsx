// StreamHub para Vega OS: un WebView a pantalla completa con el lanzador común de televisores
// (assets/launcher, copiado de StreamHub.TV/tizen). El lanzador pide la dirección del PC principal
// y abre su interfaz TV (/tv/index.html?platform=vega), que se vincula con un código como en Samsung.
import React, { useRef } from 'react';
import { BackHandler, StyleSheet, View } from 'react-native';
import { WebView } from '@amazon-devices/webview';

export const App = () => {
  const web = useRef(null);
  return (
    <View style={styles.root}>
      <WebView
        ref={web}
        hasTVPreferredFocus={true}
        source={{ uri: 'file:///pkg/assets/launcher/index.html' }}
        javaScriptEnabled={true}
        domStorageEnabled={true}
        // El PC principal se sirve por HTTP en la red local (como en Samsung y Hisense).
        mixedContentMode={'always'}
        mediaPlaybackRequiresUserAction={false}
        // Atrás llega a la página como Escape (27): la interfaz decide si vuelve o pregunta antes de salir.
        allowSystemKeyEvents={true}
        onCloseWindow={() => BackHandler.exitApp()}
      />
    </View>
  );
};

const styles = StyleSheet.create({ root: { flex: 1, backgroundColor: '#0b0e14' } });
