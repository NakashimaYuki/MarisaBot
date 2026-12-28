<template>
    <MaiCardShell v-if="song" class="mai-titles" :bg-key="topKey" :accent="themeMain">
        <MaiSongMetaBar :from="song.From" :type="song.Type" :song-id="song.Id"/>

        <div class="tt-heading flex items-end gap-5 mt-4">
            <MaiCover :song-id="song.Id" :size="112" :frame-radius="19" :img-radius="14"/>
            <MaiSongHeading :title="song.Title" :artist="song.Artist" :max="60" :min="26" :player="player.Nickname"
                            :artist-size="16" :row-top="8" :artist-top="6"/>
        </div>

        <div class="flex items-center gap-4 mt-5 mb-3">
            <span class="font-rodin text-[18px] tracking-[0.28em] text-white/75">TITLES</span>
            <div class="flex-1 h-[2px] rounded-full bg-white/20"></div>
            <span class="tt-stat">
                <b>{{ achievedCount }}</b> / {{ songTitles.length }} 已达成
                <span v-if="unknownCount"> · {{ unknownCount }} 项无法判定</span>
            </span>
        </div>

        <div ref="listEl" class="tt-list">
            <div v-for="t in songTitles" :key="t.id" class="tt-row" :class="{'tt-wide': wideIds.has(t.id)}">
                <span class="tt-plate" :class="{rainbow: t.rare === 'Rainbow'}" :style="titlePlate(t)">
                    <span class="tt-name">{{ t.name }}</span>
                </span>
                <span class="tt-cond">{{ t.text }}</span>
                <span v-if="t.achieved === true" class="tt-state tt-ok">已达成</span>
                <span v-else-if="t.achieved === false" class="tt-state tt-no">未达成</span>
                <span v-else class="tt-state tt-na">无法判定</span>
            </div>
            <div v-if="titlesDb && pendingTitlesDb && !songTitles.length" class="tt-empty">暂无称号数据</div>
        </div>

        <footer class="mt-6">
            <span class="footer-text">MARISA BOT · SONG TITLES</span>
        </footer>
    </MaiCardShell>
</template>

<script setup lang="ts">
import {computed, nextTick, ref, watch} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {context_get} from '@/GlobalVars'
import {isTitleAchieved, titlesForSong} from '@/components/maimai/utils/song_titles'
import type {SongTitle, SongTitlesDatabase} from '@/components/maimai/utils/song_titles'
import {themeMainOf, bgKeyOf, isUtageId} from '@/components/maimai/utils/song_card'
import MaiCardShell from '@/components/maimai/MaiCardShell.vue'
import MaiSongMetaBar from '@/components/maimai/MaiSongMetaBar.vue'
import MaiSongHeading from '@/components/maimai/MaiSongHeading.vue'
import MaiCover from '@/components/maimai/MaiCover.vue'

interface ChartScore {
    LevelIndex: number; Level: string; Constant: number; Charter: string; MaxDx: number
    Played: boolean; Achievement: number | null; Rank: string | null; Ra: number | null
    Fc: string | null; Fs: string | null; DxScore: number | null
}
interface ScoreData {
    Song: { Id: number; Title: string; Type: string; Artist: string; Genre: string; Bpm: number; From: string; IsNew: boolean }
    Player: { Nickname: string }
    Charts: ChartScore[]
}

const route = useRoute()
const data  = ref<ScoreData | null>(null)

const song   = computed(() => data.value?.Song ?? null)
const player = computed(() => data.value?.Player ?? {Nickname: ''})
const charts = computed(() => data.value?.Charts ?? [])

axios.get(context_get, {params: {id: route.query.id, name: 'SongScore'}}).then(res => {
    data.value = typeof res.data === 'string' ? JSON.parse(res.data) : res.data
})

// ── 当前曲库与预存称号：曲库可选到完整歌曲 ID 时即可查询 ──
const titlesDb = ref<SongTitlesDatabase | null>(null)
const pendingTitlesDb = ref<SongTitlesDatabase | null>(null)
axios.get('/assets/maimai/song_titles.json')
    .then(r => { titlesDb.value = r.data })
    .catch(() => { titlesDb.value = {} })
axios.get('/assets/maimai/song_titles_pending.json')
    .then(r => { pendingTitlesDb.value = r.data })
    .catch(() => { pendingTitlesDb.value = {} })

const songTitles = computed(() => {
    if (!song.value) return []
    return titlesForSong(song.value.Id, titlesDb.value, pendingTitlesDb.value)
        .map(t => ({...t, achieved: isTitleAchieved(t, charts.value)}))
})
const achievedCount = computed(() => songTitles.value.filter(t => t.achieved === true).length)
const unknownCount = computed(() => songTitles.value.filter(t => t.achieved === null).length)

const listEl = ref<HTMLElement | null>(null)
const wideIds = ref(new Set<number>())

// 两份数据库可能先后到达。按本次渲染的自然板宽分行，不让旧测量覆盖新列表。
watch(songTitles, async titles => {
    await nextTick()
    await document.fonts.ready
    const list = listEl.value
    if (!list || titles !== songTitles.value) return
    const column = parseFloat(getComputedStyle(list).getPropertyValue('--plate-column'))
    const wide = new Set<number>()
    list.querySelectorAll<HTMLElement>('.tt-plate').forEach((plate, i) => {
        if (plate.offsetWidth > column) wide.add(titles[i].id)
    })
    wideIds.value = wide
})

const PIC = '/assets/maimai/pic'
function titlePlate(t: SongTitle) { return {backgroundImage: `url(${PIC}/shougou/UI_CMN_Shougou_${t.rare}.png)`} }

const isUtage = computed(() => isUtageId(song.value?.Id ?? 0))
const topIdx = computed(() => Math.max(0, charts.value.length - 1))
const topKey = computed(() => bgKeyOf(topIdx.value, isUtage.value))
const themeMain = computed(() => themeMainOf(topIdx.value, isUtage.value))
</script>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>

<style scoped lang="postcss">
.tt-heading :deep(.mai-title),
.tt-heading :deep(.player-inline) {
    overflow: hidden;
    text-overflow: ellipsis;
}

.tt-heading :deep(.artist-line) {
    font-family: 'SEGA NewRodin', 'Microsoft YaHei', sans-serif;
}

.tt-heading :deep(.player-inline) {
    max-width: 48%;
    font-size: 19px;
}

.tt-stat {
    font: 700 17px 'Torus', 'Microsoft YaHei', sans-serif;
    color: #f2edf7;
    font-variant-numeric: tabular-nums;
    white-space: nowrap;
}

.tt-stat b, .tt-ok { color: #ffdc66; }
.tt-stat span { color: #c9bfd6; }

.tt-list {
    --plate-column: 272px;
    --plate-max: 400px;
    --plate-height: 32px;
    --cap: 24px;
    border-radius: 14px;
    background: linear-gradient(120deg, #10091da6, #0804108c);
    box-shadow: inset 0 1px 0 #ffffff14, inset 0 0 0 1px #ffffff0d;
}

.tt-row {
    display: grid;
    grid-template-columns: var(--plate-column) minmax(0, 1fr) 72px;
    grid-template-areas: 'plate condition state';
    align-items: center;
    gap: 4px 16px;
    min-height: 50px;
    padding: 8px 16px 8px 0;
}

.tt-row + .tt-row { border-top: 1px solid #ffffff17; }

.tt-wide {
    grid-template-areas:
        'plate plate state'
        'condition condition .';
    padding-block: 10px 12px;
}

.tt-wide .tt-cond { padding-left: 4px; }

/* 底层始终拉伸整图。等比端帽覆盖宽度 ≥ 16/276 × 400px，文字另留安全区。 */
.tt-plate {
    grid-area: plate;
    justify-self: start;
    position: relative;
    isolation: isolate;
    width: max-content;
    min-width: 200px;
    max-width: var(--plate-max);
    height: var(--plate-height);
    padding-inline: var(--cap);
    background-size: 100% 100%;
}

.tt-plate:not(.rainbow) { background-clip: content-box; }

.tt-plate::before, .tt-plate::after {
    content: '';
    position: absolute;
    z-index: -1;
    top: 0;
    bottom: 0;
    width: var(--cap);
    background-image: inherit;
    background-size: auto 100%;
    background-repeat: no-repeat;
}

.tt-plate::before { left: 0; background-position: left center; }
.tt-plate::after { right: 0; background-position: right center; }

/* 虹框中段也有渐变。短板保持原比例，长板在完整覆盖区以外再过渡 12px。 */
.tt-plate.rainbow { min-width: calc(var(--plate-height) * 276 / 36); }
.rainbow::before, .rainbow::after { width: calc(var(--cap) + 12px); }
.rainbow::before { mask-image: linear-gradient(to right, black var(--cap), transparent); }
.rainbow::after { mask-image: linear-gradient(to left, black var(--cap), transparent); }

/* 官方称号以日西文排版，亮面中心略高于整张底板中心。 */
.tt-name {
    display: block;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    text-align: center;
    font: 700 14px/29px 'SEGA NewRodin', 'Microsoft YaHei', sans-serif;
    color: #30263c;
}

.tt-cond {
    grid-area: condition;
    min-width: 0;
    overflow-wrap: anywhere;
    font: 700 16px/1.45 'Torus', 'Microsoft YaHei', sans-serif;
    color: #e7e0ef;
}

.tt-state {
    grid-area: state;
    justify-self: end;
    font: 700 16px 'Microsoft YaHei', sans-serif;
    white-space: nowrap;
}

.tt-ok::before {
    content: '';
    display: inline-block;
    width: 12px;
    height: 7px;
    margin-right: 6px;
    vertical-align: 4px;
    transform: rotate(-45deg);
    border-left: 2px solid;
    border-bottom: 2px solid;
}

.tt-no { color: #c0b5cb; }
.tt-na { color: #b0a3be; font-size: 15px; }
.tt-empty {
    padding: 18px;
    text-align: center;
    font: 700 16px 'Microsoft YaHei', sans-serif;
    color: #c9bfd6;
}

.footer-text { letter-spacing: .28em; color: #ffffff80; }
</style>
