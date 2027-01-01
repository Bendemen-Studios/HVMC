import test from 'node:test';
import assert from 'node:assert/strict';
import { validateReleaseInput, inferMinecraftVersionFromModList, suggestNextModpackVersion, selectFabricProfile, allowLauncherDowngradeOnPublish } from '../release-management.js';

test('accepts a launcher release whose tag matches its version', () => {
  assert.deepEqual(
    validateReleaseInput({ channel: 'launcher', version: '3.63', sourceRef: 'v3.63', notes: 'Stable release' }),
    { channel: 'launcher', version: '3.63', sourceRef: 'v3.63', notes: 'Stable release' }
  );
});

test('accepts a central modpack release pinned to a full commit SHA', () => {
  const sourceRef = 'a'.repeat(40);
  assert.equal(validateReleaseInput({ channel: 'modpack', version: '1.4', sourceRef, contentFolder: '26.3' }).sourceRef, sourceRef);
});

test('rejects unknown channels and malformed versions', () => {
  assert.throws(() => validateReleaseInput({ channel: 'organization-modpack', version: '1.0', sourceRef: 'a'.repeat(40) }));
  assert.throws(() => validateReleaseInput({ channel: 'modpack', version: 'latest', sourceRef: 'a'.repeat(40) }));
});

test('rejects launcher tags that do not match the submitted version', () => {
  assert.throws(() => validateReleaseInput({ channel: 'launcher', version: '3.63', sourceRef: 'v3.64' }));
});

test('rejects modpack refs that are not full commit SHAs', () => {
  assert.throws(() => validateReleaseInput({ channel: 'modpack', version: '1.4', sourceRef: 'main', contentFolder: '26.3' }));
});

test('detects Minecraft version from the mod list filenames', () => {
  assert.equal(inferMinecraftVersionFromModList([
    { path: 'content/26.2/mods/sodium-fabric-0.9.2+mc26.2.jar' },
    { path: 'content/26.2/mods/dynamic-fps-minecraft-26.2.0.jar' },
    { path: 'content/26.2/mods/appleskin-fabric-mc26.2-3.0.10.jar' },
    { path: 'content/26.2/config/options.txt' }
  ]), '26.2');
});

test('rejects mod lists with missing or conflicting Minecraft versions', () => {
  assert.throws(() => inferMinecraftVersionFromModList([
    { path: 'content/26.3/mods/smart-fps-booster-2.0.0.jar' }
  ]), /niet uit de modlijst/);
  assert.throws(() => inferMinecraftVersionFromModList([
    { path: 'content/26.3/mods/mod-mc26.2.jar' },
    { path: 'content/26.3/mods/mod-mc26.3.jar' }
  ]), /meerdere Minecraft-versies/);
});

test('suggests the next modpack minor version', () => {
  assert.equal(suggestNextModpackVersion('1.4'), '1.5');
  assert.equal(suggestNextModpackVersion('1.9'), '1.10');
  assert.equal(suggestNextModpackVersion('12.99'), '12.100');
  assert.equal(suggestNextModpackVersion('invalid'), '1.0');
  assert.equal(suggestNextModpackVersion('1.2.3'), '1.0');
});


test('requires an explicit versioned folder for modpack releases', () => {
  const sourceRef = 'b'.repeat(40);
  assert.equal(validateReleaseInput({ channel: 'modpack', version: '1.5', sourceRef, contentFolder: '26.3' }).contentFolder, '26.3');
  assert.throws(() => validateReleaseInput({ channel: 'modpack', version: '1.5', sourceRef }), /GitHub-contentmap/);
  assert.equal(validateReleaseInput({ channel: 'modpack', version: '1.5', sourceRef, contentFolder: '26.4' }).contentFolder, '26.4');
});

test('infers only the requested channel from a commit containing multiple modpacks', () => {
  const files = [
    { path: 'content/26.2/mods/a-mc26.2.jar' },
    { path: 'content/26.3/mods/b-mc26.3.jar' }
  ];
  assert.equal(inferMinecraftVersionFromModList(files, '26.2'), '26.2');
  assert.equal(inferMinecraftVersionFromModList(files, '26.3'), '26.3');
  assert.throws(() => inferMinecraftVersionFromModList(files), /meerdere contentkanalen/);
});


test('accepts a modpack folder discovered in GitHub without a hard-coded allowlist', () => {
  const sourceRef = 'c'.repeat(40);
  assert.equal(validateReleaseInput({ channel: 'modpack', version: '1.6', sourceRef, contentFolder: '26.4-preview' }).contentFolder, '26.4-preview');
  assert.throws(() => validateReleaseInput({ channel: 'modpack', version: '1.6', sourceRef, contentFolder: '../private' }), /geldige GitHub-contentmap/);
});

test('infers Minecraft version from a newly added content folder', () => {
  assert.equal(inferMinecraftVersionFromModList([
    { path: 'content/26.4-preview/mods/example-mc26.4.jar' }
  ], '26.4-preview'), '26.4');
});

test('resolves a missing Fabric profile from official compatible stable loader metadata', () => {
  const profile = selectFabricProfile(
    { indexFiles: [{ path: 'content/26.3/mods/mod-mc26.3.jar' }], contentFolder: '26.3' },
    '26.3',
    [
      { loader: { version: '0.20.1', stable: true } },
      { loader: { version: '0.19.5', stable: true } }
    ]
  );
  assert.equal(profile, 'fabric-loader-0.20.1-26.3');
});
test('keeps an existing indexed Fabric profile when it matches the selected Minecraft version', () => {
  assert.equal(selectFabricProfile(
    { indexFiles: [{ path: 'content/26.2/versions/fabric-loader-0.19.3-26.2/fabric-loader-0.19.3-26.2.json' }], contentFolder: '26.2' },
    '26.2'
  ), 'fabric-loader-0.19.3-26.2');
});


test('explicitly selecting an already-current launcher pins newer PCs to it', () => {
  assert.equal(allowLauncherDowngradeOnPublish('launcher','3.110','3.110',true), true);
  assert.equal(allowLauncherDowngradeOnPublish('launcher','3.111','3.110',true), true);
  assert.equal(allowLauncherDowngradeOnPublish('launcher','3.110','3.111',false), false);
  assert.equal(allowLauncherDowngradeOnPublish('launcher','3.111','3.110',false), true);
  assert.equal(allowLauncherDowngradeOnPublish('launcher','3.110','3.111',true), false);
  assert.equal(allowLauncherDowngradeOnPublish('launcher','3.110','3.110',undefined), false);
  assert.equal(allowLauncherDowngradeOnPublish('launcher','3.111','3.110',undefined), true);
  assert.equal(allowLauncherDowngradeOnPublish('modpack','1.4','1.3',true), false);
});
