<template>
    <MaiCardShell v-if="data" class="multi-batch" data-game="maimai" :width="width" :bg-key="bgKeyOf(3, false)" :accent="accent"
                  :style="{'--accent': accent, '--players': data.Players.length, '--player-column': playerColumnWidth + 'px'}">
        <header class="batch-header">
            <div class="batch-heading">
                <img :src="versionLogoSrc(data.Version)" class="version-logo" alt="">
                <div><div class="eyebrow">MARISA BOT · VERSUS</div><h1>多人对战</h1></div>
            </div>
            <div class="badges">
                <div v-if="data.Round" class="badge"><span>ROUND</span><strong>{{ pad(data.Round) }}</strong></div>
                <div v-if="pageCount > 1" class="badge"><strong>{{ pad(data.Page) }}</strong><span>/ {{ pad(pageCount) }}</span></div>
            </div>
        </header>

        <div class="scope-line">
            <span class="scope-chip">{{ data.Title }}</span>
            <span>{{ data.TotalCharts }} 谱面</span>
            <span class="separator">·</span>
            <span>{{ data.Players.length }} 人</span>
        </div>

        <section class="battle-list">
            <div class="grid-row table-head">
                <div class="song-label">
                    <span>曲目 / 谱面</span>
                    <small>本页 {{ data.Rows.length }} 谱面 · 对位胜场</small>
                </div>
                <div v-for="(player, index) in data.Players" :key="index" class="player-head" :class="{champion: player.Place === 1}"
                     :style="{'--place-color': placeColor(player.Place)}">
                    <span class="player-place"><b>{{ player.Place }}</b>{{ placeSuffix(player.Place) }}</span>
                    <span class="player-name" :class="{'has-han': /[㐀-鿿]/.test(player.Name)}" :title="player.Name">{{ player.Name }}</span>
                    <span class="player-points"><b>{{ formatPoints(player.Points) }}</b><i>/</i>{{ player.Matchups }}</span>
                </div>
            </div>
            <article v-for="(row, index) in data.Rows" :key="row.Song.Id + ':' + row.LevelIndex" class="grid-row battle-row">
                <div class="song-cell">
                    <span class="row-number">{{ pad((data.Page - 1) * data.PageSize + index + 1) }}</span>
                    <MaiCover :song-id="row.Song.Id" :size="52" :frame-radius="9" :img-radius="6"/>
                    <div class="song-copy">
                        <div class="song-title" :class="{'has-han': hasHanWithoutKana(row.Song.Title)}" :title="row.Song.Title">{{ row.Song.Title }}</div>
                        <div class="chart-meta"><b :style="{color: DIFF_COLORS[row.LevelIndex]}">{{ DIFF_NAMES[row.LevelIndex] }} {{ row.Level }}</b><span class="constant">{{ row.Constant.toFixed(1) }}</span></div>
                    </div>
                </div>
                <div v-for="(cell, column) in row.Cells" :key="column" class="score-cell"
                     :class="{best: cell.Score.State === 'played' && cell.Place === 1 && playedCount(row) > 1}">
                    <template v-if="cell.Score.State === 'played'">
                        <div class="achievement">{{ cell.Score.Achievement!.toFixed(4) }}<small>%</small></div>
                        <div class="score-badges">
                            <img :src="rankIcon(cell.Score.Rank)" class="rank" alt="">
                            <img v-if="cell.Score.Fc" :src="markIcon(cell.Score.Fc)" class="mark" alt="">
                            <img v-if="cell.Score.Fs" :src="markIcon(cell.Score.Fs)" class="mark" alt="">
                        </div>
                    </template>
                    <span v-else class="missing">—</span>
                </div>
            </article>
        </section>

        <MaiVersusStandings v-if="data.Standings.length" :standings="data.Standings" :rounds="data.Round" :accent="accent" enhanced/>

        <footer class="batch-footer">
            <div><span class="footer-text">MARISA BOT · VERSUS</span><span class="range-label">第 {{ (data.Page - 1) * data.PageSize + 1 }}–{{ (data.Page - 1) * data.PageSize + data.Rows.length }} / {{ data.TotalCharts }} 谱面 · 分数为本轮对位胜场</span></div>
            <span v-if="data.Page < pageCount" class="hint">发送 p{{ data.Page + 1 }} 查看下一页</span>
            <span v-else-if="data.Round" class="hint">发送「开始」进行下一轮</span>
        </footer>
    </MaiCardShell>
</template>

<script setup lang="ts">
import {computed, ref} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {context_get} from '@/GlobalVars'
import MaiCardShell from '@/components/maimai/MaiCardShell.vue'
import MaiCover from '@/components/maimai/MaiCover.vue'
import MaiVersusStandings from '@/components/versus/VersusStandings.vue'
import {DIFF_COLORS, DIFF_NAMES, bgKeyOf, versionLogoSrc} from '@/components/maimai/utils/song_card'
import {formatPoints, markIcon, placeColor, placeSuffix, rankIcon, type VersusChart, type VersusStanding} from '@/components/maimai/utils/versus'

interface PlayerView { Name: string; Place: number; Points: number; Matchups: number }
interface PageData { Title: string; Version: string; Round: number; Players: PlayerView[]; Page: number; PageSize: number; TotalCharts: number; Rows: VersusChart[]; Standings: VersusStanding[] }

const route = useRoute()
const data = ref<PageData | null>(null)
axios.get(context_get, {params: {id: route.query.id, name: 'versusMultiBatch'}}).then(res => {
    data.value = typeof res.data === 'string' ? JSON.parse(res.data) : res.data
})
const accent = DIFF_COLORS[3]
const pageCount = computed(() => data.value ? Math.max(1, Math.ceil(data.value.TotalCharts / data.value.PageSize)) : 1)
const playerColumnWidth = 136
const width = computed(() => Math.max(960, 96 + 340 + (data.value?.Players.length ?? 2) * playerColumnWidth))
function hasHanWithoutKana(s: string) { return /[\u3400-\u9fff]/.test(s) && !/[\u3040-\u30ff]/.test(s) }
function pad(n: number) { return n.toString().padStart(2, '0') }
function playedCount(row: VersusChart) { return row.Cells.filter(c => c.Score.State === 'played').length }
</script>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>
<style scoped lang="postcss">
.mai-card {
    --vs-surface:rgba(10, 8, 23, .72);
    --vs-border:rgba(236, 228, 255, .16);
    --vs-muted:rgba(235, 229, 249, .7);
    --vs-gold:#ffd75e;
    --vs-gold-glow:rgba(255, 201, 82, .2);
    --vs-left:#79e6fa;
    --vs-right:#f2a6df;
    --vs-rodin:'SEGA NewRodin',sans-serif;
    --vs-torus:'Torus',sans-serif;
    --vs-yahei:'Microsoft YaHei',sans-serif;
    --vs-name-font:var(--vs-rodin);
}

[data-game="maimai"] {
    .has-han { --vs-name-font:var(--vs-yahei); }
    .eyebrow,.footer-text { font:700 11px/1.4 var(--vs-torus); letter-spacing:.3em; }
    .badge,.page-badge { font-family:var(--vs-torus); line-height:1.15; }
    .row-number { min-width:19px; width:auto; font:700 12px/1.4 var(--vs-torus); white-space:nowrap; }
    .chart-meta .constant { font:700 12px/1.4 var(--vs-torus); translate:0 -1px; }
    .song-id { font:700 11px/1.4 var(--vs-torus); }
    .chart-meta>b { line-height:1.4; }
    .song-title { display:-webkit-box; -webkit-box-orient:vertical; -webkit-line-clamp:2; overflow:hidden; }
    .achievement {
        font:900 var(--vs-score-size)/1.15 var(--vs-torus);
        font-variant-numeric:tabular-nums;
        font-kerning:none;
        white-space:nowrap;
        text-align:right;
    }
    .achievement small { font-size:var(--vs-unit-size); margin-left:2px; color:inherit; opacity:.72; }
    .rank { display:block; object-fit:contain; }
}

.batch-header { display:flex; align-items:center; justify-content:space-between; }
.batch-heading { display:flex; align-items:center; gap:20px; }
.version-logo { width:112px; height:74px; object-fit:contain; }
.eyebrow { font:700 11px 'Torus',sans-serif; letter-spacing:.3em; color:#c4b9d3; }
h1 { font:900 36px 'Microsoft YaHei',sans-serif; margin:5px 0 0; letter-spacing:.08em; }
.badges { display:flex; gap:10px; }
.badge { display:flex; align-items:baseline; gap:6px; padding:8px 17px 12px; border:1px solid #ffffff2a; border-radius:14px; background:#ffffff08; font-family:'Torus',sans-serif; }
.badge strong { font-size:32px; }
.badge span { font-size:13px; letter-spacing:.18em; color:#b5a6c9; }
.scope-line { display:flex; flex-wrap:wrap; align-items:center; gap:12px; margin:20px 0 18px; font:700 14px 'Microsoft YaHei',sans-serif; color:#d4cadd; }
.scope-chip { max-width:100%; overflow-wrap:anywhere; border:1px solid #d690ed77; border-radius:99px; padding:6px 16px; background:#ba42d932; color:#f1d2ff; }
.separator { color:#9986ad; }

.grid-row { display:grid; grid-template-columns:minmax(0,1fr) repeat(var(--players),var(--player-column)); column-gap:0; }

.battle-list { display:flex; flex-direction:column; gap:6px; }
.battle-row { align-items:stretch; min-height:76px; border:1px solid #ffffff12; border-radius:12px; background:#09051458; overflow:hidden; }
.battle-row:nth-child(even) { background:#ffffff05; }
.song-cell { display:flex; align-items:center; gap:11px; padding:10px 8px 10px 12px; min-width:0; }
.row-number { font:700 12px 'Torus',sans-serif; color:#b09abc; width:19px; flex-shrink:0; text-align:center; }
.song-copy { min-width:0; }
.song-title { font:900 15px/1.32 'SEGA NewRodin',sans-serif; overflow-wrap:anywhere; color:#f8f3fb; }
.song-title.has-han { font-family:'Microsoft YaHei',sans-serif; }
.chart-meta { display:flex; align-items:center; gap:8px; margin-top:4px; white-space:nowrap; }
.chart-meta>b { font:900 10px 'SEGA NewRodin',sans-serif; }
.constant { color:#ddcce9; font:700 12px 'Torus',sans-serif; }
.score-cell { position:relative; display:flex; flex-direction:column; justify-content:center; align-items:center; gap:5px; min-width:0; }
.batch-footer { display:flex; justify-content:space-between; align-items:end; margin-top:20px; }
.batch-footer>div { display:flex; flex-direction:column; gap:8px; }
.range-label { color:#b29bc2; font:700 11px 'Microsoft YaHei',sans-serif; }
.hint { color:#bba7c9; font:700 12px 'Microsoft YaHei',sans-serif; }

.multi-batch[data-game="maimai"] {
    --vs-score-size:19px;
    --vs-unit-size:11px;

    /* 用内描边保留 340px 曲目区和完整的玩家列宽。 */
    .battle-list {
        gap:0;
        border-radius:16px;
        overflow:hidden;
        background:var(--vs-surface);
        box-shadow:inset 0 0 0 1px var(--vs-border);
    }
    .table-head { align-items:stretch; background:linear-gradient(180deg,#ffffff0e,#ffffff05); }
    .song-label {
        display:flex;
        flex-direction:column;
        justify-content:center;
        gap:7px;
        padding:14px 20px;
        font:700 18px var(--vs-yahei);
        color:#f4ebff;
    }
    .song-label small { font-size:13px; color:var(--vs-muted); }
    .player-head,.score-cell { box-shadow:inset 1px 0 #ebe2ff1c; }
    .player-head {
        display:flex;
        flex-direction:column;
        justify-content:center;
        align-items:center;
        min-width:0;
        gap:4px;
        padding:9px 8px 10px;
        border-top:3px solid var(--place-color);
        background:linear-gradient(180deg,color-mix(in srgb,var(--place-color) 8%,transparent),transparent);
    }
    .player-head.champion {
        background:radial-gradient(100% 120% at 50% 0,var(--vs-gold-glow),transparent),#ffd75e08;
    }
    .player-place { font:700 11px/1.2 var(--vs-torus); letter-spacing:.04em; color:var(--place-color); }
    .player-place b { margin-right:1px; font-size:22px; font-weight:900; }
    .player-name {
        max-width:100%;
        white-space:nowrap;
        overflow:hidden;
        text-overflow:ellipsis;
        font:700 13px/22px var(--vs-name-font);
    }
    .player-name.has-han { font-size:16px; }
    .player-points { font:700 12px/1.3 var(--vs-torus); font-variant-numeric:tabular-nums; color:var(--vs-muted); white-space:nowrap; }
    .player-points b { font-size:17px; color:#fff; }
    .player-points i { margin:0 3px; font-style:normal; }
    .champion .player-points b { color:var(--vs-gold); }
    .battle-row {
        min-height:78px;
        border:0;
        border-top:1px solid #ebe2ff1a;
        border-radius:0;
        background:transparent;
    }
    .battle-row:nth-of-type(even) { background:#f8f1ff08; }
    .song-cell { padding-block:8px; }
    .achievement { width:100px; color:#efe9f6; }
    .score-cell.best {
        background:linear-gradient(180deg,#ffd75e0b,#ffd75e21),radial-gradient(80% 60% at 50% 100%,#ffbc3614,transparent);
    }
    .best .achievement { color:var(--vs-gold); text-shadow:0 0 10px var(--vs-gold-glow); }
    .score-cell.best::after {
        content:"";
        position:absolute;
        inset:auto 6px 0;
        height:2px;
        border-radius:2px;
        background:var(--vs-gold);
        box-shadow:0 0 8px var(--vs-gold-glow);
    }
    .score-badges { display:flex; align-items:center; justify-content:center; gap:4px; height:20px; }
    .rank { width:44px; height:20px; }
    .mark { display:block; width:20px; height:20px; object-fit:contain; }
    .missing { color:rgba(255,255,255,.44); font:400 22px/1 var(--vs-torus); }
}
</style>
