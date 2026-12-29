import assert from 'node:assert/strict'
import {readFileSync, readdirSync} from 'node:fs'
import {after, test} from 'node:test'
import {setImmediate} from 'node:timers/promises'
import {createServer} from 'vite'
import {createSSRApp} from 'vue'
import {renderToString} from 'vue/server-renderer'
import {routeLocationKey} from 'vue-router'
import axios from 'axios'

// Run from Marisa.Frontend with node --test tests/chunithm-mate.test.mjs
const vite = await createServer({server: {middlewareMode: true, hmr: false, watch: null}, optimizeDeps: {noDiscovery: true}})
after(() => vite.close())
globalThis.window = {location: {origin: ''}}
const load = file => vite.ssrLoadModule('/src/components/chunithm/' + file)
const read = file => readFileSync('public/assets/chunithm/' + file, 'utf8')

test('song cards resolve real logos and avoid missing MATE images', async () => {
    const {versionLogo} = await load('utils/song-card.ts')
    const files = new Set(readdirSync('public/assets/chunithm/pic'))
    const songs = JSON.parse(read('SongInfo.json'))
    assert.equal(files.has('logo_mate.png'), false)
    for (const [version, expected, count] of [
        ['X-VERSE', 'logo_xverse.png', 76], ['X-VERSE-X', 'logo_xversex.png', 106], ['MATE', 'logo.png', 82]
    ]) {
        const matches = songs.filter(s => s.Version === 'CHUNITHM ' + version)
        assert.equal(matches.length, count)
        assert.ok(files.has(expected))
        for (const song of matches) assert.equal(versionLogo(song.Version), '/assets/chunithm/pic/' + expected)
    }
})

test('OP renders MATE text first, with a single row per X-VERSE version', async t => {
    const {default: component} = await load('op/OpVersion.vue')
    const songs = ['XVERSE', 'X-VERSE-X', 'X-VERSE', 'MATE', 'xversex'].map((version, Id) => ({
        Item1: 14, Item2: 3, Item3: {Id, Version: 'CHUNITHM ' + version, Constants: [2, 6, 10, 14]}
    }))
    t.mock.method(axios, 'get', async (_, {params}) => ({data: params.name === 'OverPowerSongs' ? songs : {}}))
    const app = createSSRApp(component)
    app.provide(routeLocationKey, {query: {}})
    app.mixin({serverPrefetch: () => setImmediate()})
    const html = await renderToString(app)
    const rows = html.match(/<section\b.*?<\/section>/gs)
    assert.equal(rows.length, 4) // ALL + 3 versions
    assert.match(rows[1], />MATE</)
    assert.doesNotMatch(rows[1], /<img/)
    assert.match(rows[2], /logo_xversex\.png/)
    assert.match(rows[3], /logo_xverse\.png/)
    for (const row of rows.slice(2)) assert.match(row, /<\/b> \/ 2</)
})

test('SV2 keeps signed SLP speeds, zero and integer list IDs in all six charts', async () => {
    const {Parse} = await load('utils/parser.ts')
    for (const [chart, count] of Object.entries({
        '0242_03': 22, '8330_05': 4, '3011_04': 2, '3012_03': 12, '3032_03': 28, '3077_03': 1
    })) {
        const source = read('chart/' + chart + '.c2s')
        const lines = source.split(/\r?\n/).map(line => line.split('\t'))
        const raw = lines.filter(row => row[0] === 'SLP')
        const activeIds = new Set(lines.filter(row => row[0] === 'SLA').map(row => Number(row[6])))
        const {SLP, SV2} = Parse(source)
        assert.equal(SLP.length, raw.length, chart)
        assert.equal(raw.filter(row => !Number.isInteger(Number(row[4]))).length, count)
        const displayed = SV2.flatMap(area => area.SVs)
        for (const [i, row] of raw.entries()) {
            assert.equal(SLP[i].Velocity, Number(row[4]), chart)
            assert.equal(SLP[i].Id, Number(row[5]))
            assert.equal(displayed.includes(SLP[i]), activeIds.has(SLP[i].Id), chart)
        }
    }
    for (const invalid of ['NaN', '1e999']) {
        const source = read('chart/0242_03.c2s').replace(/\t0\.500000\t1/, '\t' + invalid + '\t1')
        assert.equal(Parse(source).SLP[0].Velocity, 1)
    }
})
