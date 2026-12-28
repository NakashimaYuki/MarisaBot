<template>
    <MaiCardShell v-if="song && picked" class="mai-curve" :bg-key="bgKey" :accent="accent"
                  :style="{ '--curve-color': accent }" pad-bottom="pb-8">
        <MaiSongMetaBar :from="song.ver" :type="song.type" :song-id="songId" :bpm="song.bpm" :genre="song.genre"/>
        <div class="flex items-end gap-5 mt-7">
            <MaiCover :song-id="songId" :size="112" :frame-radius="20" :img-radius="14"/>
            <MaiSongHeading class="curve-heading" :title="song.title" :artist="song.artist" :max="64" :min="24" :row-top="0"
                            :class="{ 'han-title': useYaHei(song.title), 'han-artist': useYaHei(song.artist) }"/>
        </div>

        <header class="curve-head mt-7 mb-4">
            <span class="font-rodin">DIFFICULTY CURVE</span>
            <div class="legend">
                <span><i class="series-key"></i>{{ isDsKind ? '拟合定数' : '难度百分位' }}</span>
                <span v-if="bandPath"><i class="band-key"></i>拟合区间</span>
                <span><i class="ref-key"></i>{{ isDsKind ? '官方定数 ' + chart.ds.toFixed(1) : '同等级中位 50' }}</span>
            </div>
            <span class="diff-chip font-rodin" :style="{ color: diffColor }">{{ diffName }} {{ chart.ds.toFixed(1) }}</span>
        </header>

        <div class="curve-body">
            <div class="stats">
                <div class="stat primary">
                    <div>{{ isDsKind ? '综合拟合定数' : '同等级难度百分位' }}</div>
                    <strong>{{ primaryValue }}</strong>
                    <div v-if="isDsKind && chart.pooled != null" class="stat-sub">
                        较官方定数 <b>{{ pooledDelta }}</b>
                    </div>
                    <div v-else-if="!isDsKind" class="stat-sub">曲线范围 <b>{{ rangeText }}</b></div>
                </div>
                <div v-if="chart.score_rank" class="stat">
                    <div>同定数难度</div>
                    <strong>#{{ chart.score_rank.rank }} <small>/ {{ chart.score_rank.of }}</small></strong>
                </div>
                <div v-if="chart.badge" class="stat ap">
                    <div>{{ chart.badge.label }}</div>
                    <strong>#{{ chart.badge.rank }} <small>/ {{ chart.badge.of }}</small></strong>
                    <div class="stat-sub">同定数 AP 达成率 <b>{{ chart.badge.ap_rate_pct.toFixed(1) }}%</b></div>
                    <div class="population">{{ chart.badge.population }} · n={{ chart.badge.n }}</div>
                </div>
            </div>

            <svg :width="SVG_W" :height="SVG_H" :viewBox="`0 0 ${SVG_W} ${SVG_H}`" class="plot">
                <defs v-if="bandPath">
                    <linearGradient :id="bandId" x1="0" y1="0" x2="0" y2="1">
                        <stop offset="0%" :stop-color="accent" stop-opacity=".32"/>
                        <stop offset="50%" :stop-color="accent" stop-opacity=".42"/>
                        <stop offset="100%" :stop-color="accent" stop-opacity=".32"/>
                    </linearGradient>
                </defs>
                <rect :x="ML" :y="MT" :width="RIGHT - ML" :height="BOTTOM - MT" rx="5" fill="#050411" opacity=".32"/>
                <g v-for="v in yTicks" :key="'y' + v">
                    <line v-if="v !== reference" :x1="ML" :x2="RIGHT" :y1="Y(v)" :y2="Y(v)" stroke="white" opacity=".12"/>
                    <text :x="ML - 9" :y="Y(v) + 4" text-anchor="end" class="tick">{{ v.toFixed(isDsKind ? 1 : 0) }}</text>
                </g>
                <g v-for="v in xTicks" :key="'x' + v">
                    <line :x1="X(v)" :x2="X(v)" :y1="MT" :y2="BOTTOM" stroke="white" opacity=".065"/>
                    <text :x="X(v)" :y="SVG_H - 22" text-anchor="middle" class="tick">{{ v }}</text>
                </g>
                <path v-if="bandPath" :d="bandPath" :fill="`url(#${bandId})`"/>
                <line :x1="ML" :x2="RIGHT" :y1="Y(reference)" :y2="Y(reference)"
                      stroke="white" opacity=".56" stroke-dasharray="8 5" stroke-width="1.5"/>
                <line v-for="p in guides" :key="p[1]" :x1="ML" :x2="RIGHT" :y1="Y(p[1])" :y2="Y(p[1])"
                      :stroke="accent" opacity=".32" stroke-dasharray="2 5" stroke-width="1.2"/>
                <g v-if="chart.curve.length > 1" fill="none" :stroke="accent" stroke-linejoin="round" stroke-linecap="round">
                    <path v-if="!bandPath" :d="curvePath" stroke-width="6" opacity=".16"/>
                    <path :d="curvePath" stroke-width="3.2"/>
                </g>
                <circle v-for="p in extremes" :key="p[0]" :cx="X(p[0])" :cy="Y(p[1])" r="4.5"
                        :fill="accent" stroke="#170c21" stroke-width="1.5"/>
                <text v-for="label in labels" :key="label.text" :x="RIGHT - 5" :y="label.y"
                      text-anchor="end" class="extreme">{{ label.text }}</text>
                <text v-if="!isDsKind" class="axis" text-anchor="middle">
                    <tspan v-for="(ch, i) in axisTitle" :key="i" x="9" :y="axisStart + i * 18">{{ ch }}</tspan>
                </text>
                <text :x="(ML + RIGHT) / 2" :y="SVG_H - 3" text-anchor="middle" class="axis-en">DX Rating</text>
            </svg>
        </div>

        <footer class="mt-5 flex items-baseline justify-between gap-6">
            <div class="foot-note">数据来源：水鱼查分器</div>
            <span class="footer-text">MARISA BOT · DIFFICULTY CURVE</span>
        </footer>
    </MaiCardShell>

    <div v-else-if="noData || song" class="mai-curve mai-card w-[840px] px-12 py-10 antialiased">
        <div class="text-[26px] font-bold">暂无难度曲线数据</div>
        <div class="mt-3 text-[16px] text-white/60">数据覆盖 Lv11 及以上的常规谱面，宴会场谱面与收录后新增的曲目暂不支持。</div>
    </div>
</template>

<script setup lang="ts">
import {computed, ref, useId} from 'vue'
import {area, curveMonotoneX, line} from 'd3'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {DIFF_NAMES, DIFF_COLORS, bgKeyOf} from '@/components/maimai/utils/song_card'
import MaiCardShell from '@/components/maimai/MaiCardShell.vue'
import MaiSongMetaBar from '@/components/maimai/MaiSongMetaBar.vue'
import MaiSongHeading from '@/components/maimai/MaiSongHeading.vue'
import MaiCover from '@/components/maimai/MaiCover.vue'

interface Badge {
    label: string; rank: number; of: number; scope: string; basis: string
    ap_rate_pct: number; n: number; population: string
}
interface ScoreRank { rank: number; of: number; scope: string }
interface CurveChart {
    li: number; ds: number; kind: string; curve: number[][]; band_pct?: number | null
    badge: Badge | null; score_rank: ScoreRank | null; pooled: number | null; n: number
}
interface CurveSong {
    title: string; type: string; artist: string; bpm: number; genre: string; ver: string
    charts: CurveChart[]
}

const route  = useRoute()
const songId = Number(route.query.id)
const song   = ref<CurveSong | null>(null)
const noData = ref(false)

axios.get('/assets/maimai/difficulty_curves.json').then(res => {
    const s = res.data[String(songId)] as CurveSong | undefined
    if (s?.charts?.length) song.value = s
    else noData.value = true
}).catch(() => { noData.value = true })

// idx 查询参数显式指定难度（该难度无数据则走兜底卡）；缺省取 MASTER，无 MASTER 数据时取定数最高
const picked = computed<CurveChart | undefined>(() => {
    const cs = song.value?.charts
    if (!cs?.length) return
    const selected = route.query.idx !== undefined
        ? cs.find(c => c.li === Number(route.query.idx))
        : cs.find(c => c.li === 3) ?? cs.reduce((a, b) => b.ds > a.ds ? b : a)
    return selected?.curve?.length ? selected : undefined
})
const chart = computed<CurveChart>(() => picked.value!)

const isDsKind = computed(() => chart.value.kind === 'fitted_ds')
const diffName  = computed(() => DIFF_NAMES[Math.min(chart.value.li, 4)])
const diffColor = computed(() => DIFF_COLORS[Math.min(chart.value.li, 4)])
// Re:MASTER 淡紫在深底上可读性优于 MASTER 紫，两档紫谱曲线统一用淡紫
const accent = computed(() => chart.value.li >= 3 ? DIFF_COLORS[4] : diffColor.value)

function useYaHei(text: string) {
    return /[\u3400-\u9fff]/.test(text) && !/[\u3040-\u30ff]/.test(text)
}

const primaryValue = computed(() => {
    const c = chart.value
    if (isDsKind.value) return c.pooled == null ? '—' : (c.ds + c.pooled).toFixed(2)
    return c.band_pct?.toFixed(1) ?? '—'
})
const pooledDelta = computed(() => {
    const difference = chart.value.pooled!
    const precision = difference !== 0 && Math.abs(difference) < 0.005 ? 3 : 2
    return (difference > 0 ? '+' : '') + difference.toFixed(precision)
})

// 840 - 2 × 48 - 218 - 20 = 506。底部另留一行给紧贴下界的极值标注。
const SVG_W = 506, SVG_H = 316
const ML = 64, MT = 26, RIGHT = SVG_W - 10, BOTTOM = SVG_H - 54
const axisTitle = '同等级难度百分位'
const axisStart = (MT + BOTTOM - (axisTitle.length - 1) * 18) / 2 + 5
const reference = computed(() => isDsKind.value ? chart.value.ds : 50)
const xDomain = computed(() => {
    const points = chart.value.curve
    return [points[0][0] - 300, points[points.length - 1][0] + 300]
})

function halfWidth(p: number[]) {
    return isDsKind.value ? 2 * (p[2] ?? 0) : 0
}

const envelope = computed(() => ({
    low: Math.min(...chart.value.curve.map(p => p[1] - halfWidth(p))),
    high: Math.max(...chart.value.curve.map(p => p[1] + halfWidth(p))),
}))

const yTicks = computed(() => {
    if (!isDsKind.value) return [0, 25, 50, 75, 100]
    const min = Math.min(chart.value.ds, envelope.value.low) - 0.02
    const max = Math.max(chart.value.ds, envelope.value.high) + 0.02
    // 在整数格上对齐上下界，优先取能容纳完整区间的最细步长。
    const step = [0.1, 0.2, 0.5, 1].find(s => Math.ceil(max / s) - Math.floor(min / s) <= 5)
        ?? Math.ceil((max - min) / 4)
    let lo = Math.floor(min / step)
    let hi = Math.ceil(max / step)
    while (hi - lo < 3) {
        if (min - lo * step < hi * step - max) lo--
        else hi++
    }
    return Array.from({length: hi - lo + 1}, (_, i) => Number(((lo + i) * step).toFixed(1)))
})

function X(v: number) {
    const [x0, x1] = xDomain.value
    return ML + (v - x0) / (x1 - x0) * (RIGHT - ML)
}
function Y(v: number) {
    const ticks = yTicks.value
    const hi = ticks[ticks.length - 1]
    return MT + (hi - v) / (hi - ticks[0]) * (BOTTOM - MT)
}

const xTicks = computed(() => {
    const [x0, x1] = xDomain.value
    const span = x1 - x0
    const step = span <= 1400 ? 250 : span <= 3200 ? 500 : 1000
    const ticks = []
    for (let v = Math.ceil(x0 / step) * step; v <= x1; v += step) {
        if (X(v) <= SVG_W - 28) ticks.push(v)
    }
    return ticks
})

// 主线和区间边界均逐段单调，等值区间保持水平。
const bandId = useId()
const curvePath = computed(() => line<number[]>()
    .x(p => X(p[0])).y(p => Y(p[1])).curve(curveMonotoneX)(chart.value.curve))
const bandPath = computed(() => {
    const points = chart.value.curve
    if (!isDsKind.value || points.length < 2 || !points.some(p => halfWidth(p) > 0)) return null
    return area<number[]>().x(p => X(p[0]))
        .y0(p => Y(p[1] - halfWidth(p))).y1(p => Y(p[1] + halfWidth(p)))
        .curve(curveMonotoneX)(points)
})

const maximum = computed(() => chart.value.curve.reduce((a, b) => b[1] > a[1] ? b : a))
const minimum = computed(() => chart.value.curve.reduce((a, b) => b[1] < a[1] ? b : a))
const extremes = computed(() => maximum.value === minimum.value ? [maximum.value] : [maximum.value, minimum.value])
const compact = computed(() => Y(minimum.value[1]) - Y(maximum.value[1]) < 32)
const guides = computed(() => compact.value ? [] : extremes.value.filter(p =>
    [reference.value, ...yTicks.value].every(v => Math.abs(Y(v) - Y(p[1])) > 3)))

function formatPoint(p: number[]) {
    return p[1].toFixed(isDsKind.value ? 2 : 1)
}
const rangeText = computed(() => {
    const low = formatPoint(minimum.value), high = formatPoint(maximum.value)
    return low === high ? low : low + ' – ' + high
})
const labels = computed(() => {
    // 数值取自真实极值；基线在拟合区间外，并为虚线两侧各留出 10px。
    const refY = Y(reference.value)
    const above = Y(envelope.value.high) - 10
    const below = Y(envelope.value.low) + 16
    const nearTop = Math.abs(above - 5 - refY) < 10
    const bottom = Math.abs(below - 5 - refY) < 10 ? refY + 16 : below
    if (compact.value) return [{text: rangeText.value, y: nearTop ? bottom : above}]
    return [
        {text: 'MAX ' + formatPoint(maximum.value), y: nearTop ? refY - 6 : above},
        {text: 'MIN ' + formatPoint(minimum.value), y: bottom},
    ]
})

const bgKey = computed(() => bgKeyOf(chart.value?.li ?? 3, false))
</script>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>

<style scoped lang="postcss">
.mai-curve { font-family: 'Torus', 'Microsoft YaHei', sans-serif; font-variant-numeric: tabular-nums; }
.curve-heading :deep(.artist-line) { font-family: 'Torus', 'SEGA NewRodin', 'Microsoft YaHei', sans-serif; }
.han-title :deep(.mai-title), .han-artist :deep(.artist-line) { font-family: 'Torus', 'Microsoft YaHei', sans-serif; }
.curve-head, .legend, .legend span { display: flex; align-items: center; white-space: nowrap; }
.curve-head { gap: 12px; justify-content: space-between; color: #ffffffa8; font-size: 16px; letter-spacing: .16em; }
.legend { gap: 14px; color: #ffffffce; font-size: 13px; letter-spacing: 0; }
.legend span { gap: 6px; }
.legend i { width: 19px; }
.series-key { height: 3px; border-radius: 3px; background: var(--curve-color); }
.band-key { height: 9px; border-radius: 2px; background: var(--curve-color); opacity: .48; }
.ref-key { border-top: 2px dashed #ffffffa3; }
.diff-chip { font-size: 16px; padding: 4px 12px; border: 1px solid; border-radius: 999px; background: #08081070; letter-spacing: 0; }

.curve-body { display: grid; grid-template-columns: 218px minmax(0, 1fr); gap: 20px; }
.stats { display: flex; flex-direction: column; gap: 10px; }
.stat {
    display: flex;
    flex: 1 0 76px;
    flex-direction: column;
    justify-content: center;
    text-align: center;
    border-radius: 13px;
    border: 1px solid #ffffff1f;
    background: #ffffff0a;
    color: #ffffffce;
    font-size: 14px;
    line-height: 1.4;
}
.stat strong { font: 900 26px/1.45 'SEGA NewRodin', sans-serif; color: #fff; }
.stat small { font: 700 17px 'Torus', sans-serif; color: #ffffffae; }
.primary {
    flex-basis: 106px;
    border-color: color-mix(in srgb, var(--curve-color) 32%, transparent);
    background: linear-gradient(120deg, color-mix(in srgb, var(--curve-color) 16%, transparent), #ffffff06);
}
.primary strong { color: var(--curve-color); font-size: 34px; }
.ap { flex-basis: 114px; }
.stat-sub { font-size: 13px; color: #ffffffbd; }
.stat-sub b { margin-left: 3px; color: #fff; font-size: 15px; }
.population { font-size: 12.5px; color: #ffffffa8; }

.tick, .extreme { font: 700 12.5px 'SEGA NewRodin', sans-serif; fill: #ffffffce; }
.extreme { fill: #fff; paint-order: stroke; stroke: #120b1b; stroke-width: 3px; stroke-linejoin: round; }
.axis { fill: #ffffffb8; font: 13px 'Microsoft YaHei', sans-serif; }
.axis-en { fill: #ffffffbd; font: 700 14px 'Torus', sans-serif; letter-spacing: .08em; }
.foot-note, .footer-text { color: #ffffffa8; }
.footer-text { letter-spacing: .18em; }
</style>
