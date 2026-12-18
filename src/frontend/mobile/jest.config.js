module.exports = {
  preset: '@react-native/jest-preset',
  testTimeout: 20000,
  moduleNameMapper: { '^@devkrity/narad$': '<rootDir>/node_modules/@devkrity/narad/dist/index.js' },
  transformIgnorePatterns: [
    'node_modules/(?!((jest-)?react-native|@react-native(-community)?|react-native-svg|react-native-safe-area-context|@devkrity/narad)/)',
  ],
};
