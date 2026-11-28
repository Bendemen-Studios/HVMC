import test from 'node:test';
import assert from 'node:assert/strict';
import { validateReleaseInput } from '../release-management.js';

test('accepts a launcher release whose tag matches its version', () => {
  assert.deepEqual(
    validateReleaseInput({ channel: 'launcher', version: '3.63', sourceRef: 'v3.63', notes: 'Stable release' }),
    { channel: 'launcher', version: '3.63', sourceRef: 'v3.63', notes: 'Stable release' }
  );
});

test('accepts a central modpack release pinned to a full commit SHA', () => {
  const sourceRef = 'a'.repeat(40);
  assert.equal(validateReleaseInput({ channel: 'modpack', version: '1.4', sourceRef }).sourceRef, sourceRef);
});

test('rejects unknown channels and malformed versions', () => {
  assert.throws(() => validateReleaseInput({ channel: 'organization-modpack', version: '1.0', sourceRef: 'a'.repeat(40) }));
  assert.throws(() => validateReleaseInput({ channel: 'modpack', version: 'latest', sourceRef: 'a'.repeat(40) }));
});

test('rejects launcher tags that do not match the submitted version', () => {
  assert.throws(() => validateReleaseInput({ channel: 'launcher', version: '3.63', sourceRef: 'v3.64' }));
});

test('rejects modpack refs that are not full commit SHAs', () => {
  assert.throws(() => validateReleaseInput({ channel: 'modpack', version: '1.4', sourceRef: 'main' }));
});
