import {execFileSync} from 'node:child_process';
import {resolve} from 'node:path';
const patch = resolve('../patches/@devkrity__narad@0.1.0.patch');
const apply = (...args) => execFileSync('git', ['apply', '--ignore-space-change', '--directory=src/frontend/mobile/node_modules/@devkrity/narad', ...args, patch], {
  cwd: resolve('../../..'), stdio: 'pipe',
});
try {
  apply('--check', '--reverse');
} catch {
  apply();
}
