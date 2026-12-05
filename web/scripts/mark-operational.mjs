import { existsSync, writeFileSync } from 'node:fs';
import { resolve, join } from 'node:path';

const root = resolve('dist-operational');
if (!existsSync(join(root, 'index.html')) || existsSync(join(root, '.cafe-ordinary-bundle'))) {
  throw new Error('Refusing to mark a missing or ordinary bundle as operational');
}
writeFileSync(join(root, '.cafe-operational-bundle'), 'Cafe operational SPA\n', { flag: 'wx' });
