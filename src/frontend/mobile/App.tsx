import React from 'react';
import { SafeAreaProvider } from 'react-native-safe-area-context';
import { client } from './src/adapter';
import { MobileApp } from './src/MobileApp';

export default function App() {
  return (
    <SafeAreaProvider>
      <MobileApp client={client} />
    </SafeAreaProvider>
  );
}
