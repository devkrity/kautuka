#!/usr/bin/env node

import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { validateReleaseRuntimeImages } from './validate-release-runtime-images.mjs';

const digest = 'a'.repeat(64);
const baseImage = `ghcr.io/devkrity/kautuka-base@sha256:${digest}`;
const runtimeImages = [
  { id: 'kautuka-base', image: baseImage, archive: 'kautuka-base.tar' },
  { id: 'openobserve', image: 'ghcr.io/devkrity/kautuka-observability@sha256:openobserve', archive: 'openobserve.tar' },
  { id: 'git-pkgs-proxy', image: 'ghcr.io/devkrity/kautuka-package-proxy@sha256:proxy', archive: 'git-pkgs-proxy.tar' },
  { id: 'egress-boundary', image: 'ghcr.io/devkrity/kautuka-egress-boundary@sha256:boundary', archive: 'egress-boundary.tar' },
  { id: 'envoy', image: 'docker.io/envoyproxy/envoy@sha256:envoy', archive: null },
  { id: 'coredns', image: 'docker.io/coredns/coredns@sha256:coredns', archive: null },
];
const components = [
  { id: 'openobserve', image: runtimeImages[1].image },
  { id: 'git-pkgs-proxy', image: runtimeImages[2].image },
  { id: 'egress-boundary', image: runtimeImages[3].image },
  { id: 'envoy', image: runtimeImages[4].image },
  { id: 'coredns', image: runtimeImages[5].image },
];

const sidecars = validateReleaseRuntimeImages(runtimeImages, components, baseImage);
const office = { id: 'office-base', image: `ghcr.io/devkrity/kautuka-office-base@sha256:${digest}`, archive: 'kautuka-office-base.tar' };
assert.deepEqual(validateReleaseRuntimeImages([...runtimeImages, office], components, baseImage), sidecars);
for (const extras of [[office, office], [{ ...office, image: 'localhost/office:latest' }], [{ ...office, archive: null }]]) {
  assert.throws(() => validateReleaseRuntimeImages([...runtimeImages, ...extras], components, baseImage), /pinned Office/u);
}
assert.deepEqual(sidecars.map((image) => image.id), ['openobserve', 'git-pkgs-proxy', 'egress-boundary', 'envoy', 'coredns'],
  'the pinned base appliance image is tracked separately from cataloged sidecars');

assert.throws(
  () => validateReleaseRuntimeImages(runtimeImages, components, `ghcr.io/devkrity/kautuka-base@sha256:${'b'.repeat(64)}`),
  /does not match the explicit --base-image/u,
  'the embedded base image must match the release-selected digest',
);
assert.throws(
  () => validateReleaseRuntimeImages(runtimeImages, components, undefined),
  /does not match the explicit --base-image/u,
  'a pinned runtime base image must not be omitted from the compliance inventory',
);
assert.throws(
  () => validateReleaseRuntimeImages(runtimeImages, [components[1]], baseImage),
  /catalog is missing or stale for runtime image openobserve/u,
  'uncataloged sidecars must still fail closed',
);
assert.throws(
  () => validateReleaseRuntimeImages([...runtimeImages, runtimeImages[0]], components, baseImage),
  /multiple kautuka-base entries/u,
  'duplicate base image entries must be rejected',
);


const actualRuntime = JSON.parse(readFileSync(fileURLToPath(new URL('../src/backend/Kautuka.Manager/runtime-images.json', import.meta.url)), 'utf8'));
const actualCatalog = JSON.parse(readFileSync(fileURLToPath(new URL('../compliance/third-party-components.json', import.meta.url)), 'utf8'));
const actualBase = actualRuntime.images.find((image) => image.id === 'kautuka-base').image;
const actualSidecars = validateReleaseRuntimeImages(actualRuntime.images, actualCatalog.components, actualBase);
assert(actualSidecars.some((image) => image.id === 'egress-boundary'), 'the published boundary image must have compliance evidence');
assert.throws(
  () => validateReleaseRuntimeImages(actualRuntime.images, actualCatalog.components.map((component) =>
    component.id === 'egress-boundary' ? { ...component, image: 'stale' } : component), actualBase),
  /catalog is missing or stale for runtime image egress-boundary/u,
  'a stale boundary digest must fail the release check',
);

console.log('Release runtime image inventory tests passed: actual catalog and fail-closed mismatch handling.');
