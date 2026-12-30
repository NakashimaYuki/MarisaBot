<template>
    <MaiCardShell v-if="data" class="batch-card" data-game="maimai" :width="960" :bg-key="bgKeyOf(3, false)" :accent="DIFF_COLORS[3]">
        <header class="batch-header">
            <div class="batch-heading">
                <img :src="versionLogoSrc(data.Version)" class="version-logo" alt="">
                <div><div class="eyebrow">MARISA BOT · VERSUS</div><h1>批量对战</h1></div>
            </div>
            <div class="page-badge"><strong>{{ pageNumber(data.Page) }}</strong><span>/ {{ pageNumber(pageCount) }}</span></div>
        </header>

        <div class="scope-line">
            <span class="scope-chip">{{ data.Scope }}</span>
            <span>{{ data.TotalCharts }} 谱面</span>
            <span class="separator">·</span>
            <span>{{ data.SortLabel }}</span>
        </div>

        <section class="match-summary">
            <div v-for="(side, index) in sides" :key="side" class="player-summary" :class="side">
                <span :class="{'has-han': /[㐀-鿿]/.test(data.Players[index].Name)}" :title="data.Players[index].Name">{{ data.Players[index].Name }}</span>
                <div class="win-count">
                    <b>{{ wins[index] }}</b><small>胜</small>
                    <span v-if="wins[index] > wins[1 - index]" class="lead-tag">领先</span>
                </div>
            </div>
            <div class="summary-center">
                <b class="vs-emblem">VS</b>
                <span>全范围战绩</span>
                <div class="summary-stats">
                    <span class="draw">{{ data.Summary.Draws }} 平局</span>
                    <span class="unplayed">{{ data.Summary.Unplayed }} 双方未游玩</span>
                </div>
            </div>
        </section>
        <div class="match-bar">
            <span v-for="segment in summarySegments" :key="segment.type" :class="segment.type" :style="{flexGrow: segment.count}"></span>
        </div>

        <div class="table-head">
            <span>曲目 / 谱面</span>
            <span class="name-a" :class="{'has-han': /[㐀-鿿]/.test(data.Players[0].Name)}">{{ data.Players[0].Name }}</span>
            <span>胜负</span>
            <span class="name-b" :class="{'has-han': /[㐀-鿿]/.test(data.Players[1].Name)}">{{ data.Players[1].Name }}</span>
        </div>
        <section class="battle-list">
            <article v-for="(row, index) in data.Rows" :key="row.Id + ':' + row.LevelIndex" class="battle-row">
                <div class="song-cell">
                    <span class="row-number">{{ pageNumber((data.Page - 1) * data.PageSize + index + 1) }}</span>
                    <MaiCover :song-id="row.Id" :size="52" :frame-radius="9" :img-radius="6"/>
                    <div class="song-copy">
                        <div class="song-title" :class="{'has-han': hasHanWithoutKana(row.Title)}" :title="row.Title">{{ row.Title }}</div>
                        <div class="chart-meta"><b :style="{color: DIFF_COLORS[row.LevelIndex]}">{{ DIFF_NAMES[row.LevelIndex] }} {{ row.Level }}</b><span class="constant">{{ row.Constant.toFixed(1) }}</span></div>
                        <div class="song-id">{{ row.Type }} <span>·</span> ID {{ row.Id }}</div>
                    </div>
                </div>
                <div v-for="side in sides" :key="side" class="score-cell" :class="[side, {'is-win': row.Outcome === side}]" :style="{gridColumn: side === 'left' ? 2 : 4}">
                    <template v-if="scoreOf(row, side).State === 'played'">
                        <div class="achievement">{{ scoreOf(row, side).Achievement?.toFixed(4) }}<small>%</small></div>
                        <div class="score-badges">
                            <img :src="rankIcon(scoreOf(row, side).Rank)" class="rank" alt="">
                            <span class="completion">
                                <img v-if="scoreOf(row, side).Fc" :src="icon(scoreOf(row, side).Fc)" alt="">
                                <img v-if="scoreOf(row, side).Fs" :src="icon(scoreOf(row, side).Fs)" alt="">
                                <img v-if="starN(row, side)" :src="starIcon(row, side)" alt="">
                            </span>
                        </div>
                    </template>
                    <span v-else class="missing">未游玩</span>
                </div>
                <div class="outcome-cell" :class="row.Outcome">
                    <b>{{ outcomeMark(row.Outcome) }}</b>
                    <small>{{ outcomeLabel(row.Outcome) }}</small>
                </div>
            </article>
        </section>

        <footer class="batch-footer">
            <div><span class="footer-text">MARISA BOT · VERSUS</span><span class="range-label">第 {{ (data.Page - 1) * data.PageSize + 1 }}–{{ (data.Page - 1) * data.PageSize + data.Rows.length }} / {{ data.TotalCharts }} 谱面</span></div>
            <span v-if="data.Page < pageCount" class="page-help">发送 p{{ data.Page + 1 }} 查看下一页</span>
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
import {DIFF_COLORS, DIFF_NAMES, bgKeyOf, versionLogoSrc} from '@/components/maimai/utils/song_card'
import {dxScoreStar} from '@/components/maimai/utils/ordinal'

type Side = 'left' | 'right'
type Outcome = Side | 'draw' | 'unplayed'
interface Score { State: 'played' | 'unplayed'; Achievement: number | null; Rank: string | null; Fc: string; Fs: string; DxScore: number | null }
interface Row { Id: number; Title: string; Type: string; LevelIndex: number; Level: string; Constant: number; MaxDx: number; Left: Score; Right: Score; Outcome: Outcome }
interface BatchData { Scope: string; Version: string; SortLabel: string; Players: {Name: string}[]; Page: number; PageSize: number; TotalCharts: number; Summary: {LeftWins: number; RightWins: number; Draws: number; Unplayed: number}; Rows: Row[] }
const route = useRoute()
const data = ref<BatchData | null>(null)
const sides: Side[] = ['left', 'right']
const pageCount = computed(() => data.value ? Math.ceil(data.value.TotalCharts / data.value.PageSize) : 1)
const wins = computed(() => [data.value?.Summary.LeftWins ?? 0, data.value?.Summary.RightWins ?? 0])
const summarySegments = computed(() => {
    const summary = data.value?.Summary
    return [
        {type: 'left', count: wins.value[0]},
        {type: 'draw', count: summary?.Draws ?? 0},
        {type: 'unplayed', count: summary?.Unplayed ?? 0},
        {type: 'right', count: wins.value[1]},
    ]
})
axios.get(context_get, {params: {id: route.query.id, name: 'versusBatch'}}).then(res => {
    data.value = typeof res.data === 'string' ? JSON.parse(res.data) : res.data
})
function hasHanWithoutKana(s: string) { return /[\u3400-\u9fff]/.test(s) && !/[\u3040-\u30ff]/.test(s) }
function pageNumber(n: number) { return n.toString().padStart(2, '0') }
function scoreOf(row: Row, side: Side) { return side === 'left' ? row.Left : row.Right }
function rankIcon(rank: string | null) { return '/assets/maimai/pic/rank_' + (rank ?? 'd').toLowerCase().replaceAll('+', 'p') + '.png' }
function icon(name: string) { return '/assets/maimai/pic/icon_' + name + '.png' }
function starN(row: Row, side: Side) { return dxScoreStar(scoreOf(row, side).DxScore ?? 0, row.MaxDx) }
function starIcon(row: Row, side: Side) { return '/assets/maimai/pic/music_icon_dxstar_' + starN(row, side) + '.png' }
function outcomeMark(outcome: Outcome) { return ({left: '←', right: '→', draw: '=', unplayed: '—'})[outcome] }
function outcomeLabel(outcome: Outcome) { return ({left: 'WIN', right: 'WIN', draw: '平局', unplayed: '未游玩'})[outcome] }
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
    .vs-emblem {
        display:grid;
        place-items:center;
        width:64px;
        height:40px;
        padding-bottom:3px;
        border:1px solid #ede5ff59;
        border-radius:12px;
        background:linear-gradient(150deg,#392a51,#100c1f 70%);
        box-shadow:inset 0 1px #ffffff2b,0 4px 12px #03010c66;
        color:#fff;
        font:900 24px/1 var(--vs-torus);
        letter-spacing:.06em;
    }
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
.page-badge { display:flex; align-items:baseline; gap:5px; padding:8px 17px 12px; border:1px solid #ffffff2a; border-radius:14px; background:#ffffff08; font-family:'Torus',sans-serif; }
.page-badge strong { font-size:32px; }
.page-badge span { font-size:16px; color:#b5a6c9; }
.scope-line { display:flex; flex-wrap:wrap; align-items:center; gap:12px; margin:20px 0 18px; font:700 14px 'Microsoft YaHei',sans-serif; color:#d4cadd; }
.scope-chip { max-width:100%; overflow-wrap:anywhere; border:1px solid #d690ed77; border-radius:99px; padding:6px 16px; background:#ba42d932; color:#f1d2ff; }
.separator { color:#9986ad; }

.table-head,.battle-row { display:grid; grid-template-columns:minmax(0,1.65fr) minmax(0,1fr) 60px minmax(0,1fr); }
.table-head { padding:0 0 10px; font:700 12px 'Microsoft YaHei',sans-serif; color:#baa8cd; text-align:center; letter-spacing:.04em; }
.table-head>span { min-width:0; overflow-wrap:anywhere; }
.table-head>span:first-child { text-align:left; padding-left:14px; }
.battle-list { display:flex; flex-direction:column; gap:6px; }
.battle-row { align-items:stretch; min-height:88px; border:1px solid #ffffff12; border-radius:12px; background:#09051458; overflow:hidden; }
.battle-row:nth-child(even) { background:#ffffff05; }
.song-cell { display:flex; align-items:center; gap:11px; padding:10px 8px 10px 12px; min-width:0; }
.row-number { font:700 12px 'Torus',sans-serif; color:#b09abc; width:19px; flex-shrink:0; text-align:center; }
.song-copy { min-width:0; }
.song-title { font:900 15px/1.32 'SEGA NewRodin',sans-serif; overflow-wrap:anywhere; color:#f8f3fb; }
.song-title.has-han { font-family:'Microsoft YaHei',sans-serif; }
.chart-meta { display:flex; align-items:center; gap:8px; margin-top:4px; white-space:nowrap; }
.chart-meta>b { font:900 10px 'SEGA NewRodin',sans-serif; }
.constant { color:#ddcce9; font:700 12px 'Torus',sans-serif; }
.song-id { margin-top:3px; color:#aa94b9; font:700 10px 'Torus',sans-serif; letter-spacing:.05em; }
.song-id>span { margin:0 5px; color:#796786; }
.score-cell { display:flex; flex-direction:column; justify-content:center; align-items:center; gap:6px; grid-row:1; min-width:0; position:relative; }
.batch-footer { display:flex; justify-content:space-between; align-items:end; margin-top:20px; }
.batch-footer>div { display:flex; flex-direction:column; gap:8px; }
.range-label { color:#b29bc2; font:700 11px 'Microsoft YaHei',sans-serif; }
.page-help { color:#bba7c9; font:700 12px 'Microsoft YaHei',sans-serif; }

.batch-card[data-game="maimai"] {
    --vs-score-size:25px;
    --vs-unit-size:12px;
    --vs-draw:#d5c2f1;
    --vs-unplayed:repeating-linear-gradient(125deg,#70657f 0 2px,#4a405c 2px 6px);

    .match-summary {
        display:grid;
        grid-template-columns:minmax(0,1fr) 226px minmax(0,1fr);
        grid-template-areas:"left center right";
        align-items:center;
        padding:17px 22px 16px;
        border:1px solid var(--vs-border);
        border-bottom:0;
        border-radius:17px 17px 0 0;
        background:
            radial-gradient(46% 170% at 0 0,color-mix(in srgb,var(--vs-left) 17%,transparent),transparent),
            radial-gradient(46% 170% at 100% 0,color-mix(in srgb,var(--vs-right) 17%,transparent),transparent),
            var(--vs-surface);
        box-shadow:inset 0 1px #ffffff0d;
    }
    .player-summary { min-width:0; text-align:center; }
    .player-summary.left { grid-area:left; }
    .player-summary.right { grid-area:right; }
    .left,.name-a { --side-color:var(--vs-left); color:var(--side-color); }
    .right,.name-b { --side-color:var(--vs-right); color:var(--side-color); }
    .player-summary>span,.table-head>span {
        overflow:hidden;
        text-overflow:ellipsis;
        white-space:nowrap;
    }
    .player-summary>span { display:block; font:700 19px/1.5 var(--vs-name-font); }
    .player-summary>.has-han { font-size:21px; }
    .win-count {
        display:grid;
        grid-template-columns:1fr auto 1fr;
        align-items:center;
        gap:9px;
        margin-top:5px;
        font:700 14px var(--vs-yahei);
    }
    .win-count b { grid-column:2; grid-row:1; font:900 44px/52px var(--vs-torus); translate:0 -2px; }
    .win-count small { grid-column:3; grid-row:1; justify-self:start; font-size:15px; }
    .lead-tag {
        grid-column:1;
        grid-row:1;
        justify-self:end;
        padding:3px 8px;
        color:#36230c;
        background:linear-gradient(120deg,#fff2bb,var(--vs-gold));
        border-radius:6px;
        box-shadow:0 2px 10px var(--vs-gold-glow);
        font-size:12px;
    }
    .summary-center {
        grid-area:center;
        display:grid;
        justify-items:center;
        gap:7px;
        color:var(--vs-muted);
        font:700 12px var(--vs-yahei);
    }
    .summary-center>span { letter-spacing:.12em; }
    .summary-stats { display:flex; gap:15px; color:#e6dbf2; }
    .summary-stats span { display:flex; align-items:center; gap:6px; white-space:nowrap; }
    .summary-stats span::before { content:""; width:10px; height:10px; border-radius:3px; background:var(--segment); }
    .draw { --segment:var(--vs-draw); }
    .unplayed { --segment:var(--vs-unplayed); }
    .match-bar { display:flex; height:10px; overflow:hidden; border-radius:0 0 16px 16px; margin-bottom:20px; background:var(--vs-surface); }
    .match-bar span { flex-basis:0; background:var(--segment,var(--side-color)); box-shadow:inset 0 1px #ffffff3b; }

    /* 960 - 2 × 48 的内容宽度，表头与每一行各留 1px 边框。 */
    .table-head,.battle-row { grid-template-columns:344px 228px 62px 228px; }
    .table-head { border-inline:1px solid transparent; font-size:13px; line-height:1.5; color:var(--vs-muted); }
    .table-head .name-a,.table-head .name-b { padding:0 8px; font-family:var(--vs-name-font); }
    .battle-row { border-color:#ffffff19; background:var(--vs-surface); }
    .battle-row:nth-child(even) { background:linear-gradient(#ffffff08,#ffffff08),var(--vs-surface); }
    .score-cell { gap:5px; }
    .score-cell.left { --toward-center:to right; }
    .score-cell.right { --toward-center:to left; }
    .score-cell.is-win {
        background:linear-gradient(var(--toward-center),transparent,color-mix(in srgb,var(--side-color) 13%,transparent));
    }
    .score-cell.is-win::after {
        content:"";
        position:absolute;
        inset-block:16px;
        width:3px;
        border-radius:3px;
        background:var(--side-color);
        box-shadow:0 0 9px color-mix(in srgb,var(--side-color) 42%,transparent);
    }
    .left.is-win::after { right:0; }
    .right.is-win::after { left:0; }
    /* 固定七位数字的右边界，99 与 100 开头的成绩共用小数点位置。 */
    .achievement { width:128px; color:#ece6f4; }
    .is-win .achievement { color:var(--side-color); }
    .score-badges,.completion { display:flex; align-items:center; justify-content:center; height:22px; gap:6px; }
    .completion { gap:4px; }
    .completion:empty { display:none; }
    .rank { width:50px; height:22px; }
    .completion img { display:block; width:22px; height:22px; object-fit:contain; }
    .missing { color:var(--vs-muted); font:700 15px var(--vs-yahei); }

    .outcome-cell {
        grid-column:3;
        grid-row:1;
        place-self:center;
        display:grid;
        justify-items:center;
        align-content:center;
        width:44px;
        height:38px;
        border:1px solid color-mix(in srgb,currentColor 32%,transparent);
        border-radius:9px;
        background:color-mix(in srgb,currentColor 10%,#0b091b);
    }
    .outcome-cell.draw { color:var(--vs-draw); }
    .outcome-cell.unplayed { color:var(--vs-muted); }
    .outcome-cell > :is(b, small) { translate:0 -2px; }
    .outcome-cell.unplayed > b { translate:0 -3px; }
    .outcome-cell b { font:700 22px/20px 'Torus','Microsoft YaHei',sans-serif; }
    .outcome-cell small { font:700 10px/12px var(--vs-yahei); white-space:nowrap; }
    .outcome-cell.left small,.outcome-cell.right small { font-family:var(--vs-torus); letter-spacing:.06em; }
}
</style>
