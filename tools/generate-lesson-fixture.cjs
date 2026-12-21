/* Generate a synthetic fixture via the pinned original teacher export handler. */
'use strict';

const { execFileSync } = require('node:child_process');
const { writeFileSync } = require('node:fs');
const { resolve } = require('node:path');
const vm = require('node:vm');

const pinned = 'c34caf941bfc87b7772166f1792e8a4e2261a40b';
const [legacy, target] = process.argv.slice(2);
if (!legacy || !target) throw new Error('Usage: node tools/generate-lesson-fixture.cjs LEGACY OUTPUT');
if (execFileSync('git', ['-C', legacy, 'rev-parse', 'HEAD'], { encoding: 'utf8' }).trim() !== pinned)
  throw new Error('Expected the pinned, trusted original checkout');
const source = execFileSync('git', ['-C', legacy, 'show', `${pinned}:src/pack.js`], { encoding: 'utf8' });

const deck = {
  id: 'synthetic-deck',
  name: '合成题库',
  list: [
    ['1 < 2 吗？', '对', '', '', '', '', '判断题'],
    ['哪一个是偶数？', '2', '3', '5', '7', '', '单选题'],
    ['选出两个偶数', '2、4', '3', '5', '', '', '多选题'],
    ['按题图选 B', 'B', '', '', '', '', '整题截图', 'synthetic.png'],
  ],
  images: {
    'synthetic.png': 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DQAAAEgQGALFXOsAAAAABJRU5ErkJggg==',
  },
};
const elements = {
  '#exportScope': { value: 'one' },
  '#exportKind': { value: 'json' },
  '#withClasses': { checked: true },
  '#withRoster': { checked: true },
  '#shareNote': { classList: { toggle() {} } },
};
let captured;
let uid = 0;
const context = {
  act: {}, Blob, viewed: deck, deck: () => deck, decks: () => [deck], mode: 'duel', units: [],
  S: { decks: [deck], teams: [{ hero: 'hero1', name: 'SYNTHETIC_TEAM' }, { hero: 'hero2' }],
    classes: [{ people: ['SYNTHETIC_STUDENT'] }], rules: { privateRule: 'SYNTHETIC_RULE' } },
  gallery: [], starters: [{ id: 'hero1' }, { id: 'hero2' }],
  party: [{ hero: 'hero1' }, { hero: 'hero2' }], seatCount: () => 2, seatDefaults: ['hero1', 'hero2'],
  uid: () => `synthetic-${++uid}`, coverPair: () => [], usesSeats: () => true,
  rosterFields: () => ({ classes: [{ people: ['SYNTHETIC_STUDENT'] }] }),
  stopVoice() {}, library() {}, panel() {}, icon: () => '', btn: () => '',
  canLinkHTML: () => false, esc: (s) => s, $: (s) => elements[s], $$: () => [],
  say() {}, download: (name, value) => { captured = value; },
};
vm.runInNewContext(source + '\nact.packDeck(); act.exportGame();', context, { timeout: 1000 });
if (!captured || !captured.includes('SYNTHETIC_STUDENT')) throw new Error('Fixture generation failed');
writeFileSync(resolve(target), captured + '\n', { encoding: 'utf8' });
