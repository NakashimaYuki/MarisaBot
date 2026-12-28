<template>
    <MaiCardShell v-if="rows.length" class="mai-curve-rank" :class="['cols-' + colCount, { 'same-ds': dsQ != null }]"
                  :bg-key="bgKey" :background="groups.length > 1 ? longBackground : undefined"
                  :accent="accent" :width="cardWidth" pad-bottom="pb-8"
                  :style="{ '--columns': colCount, '--rank-width': rankWidth + 'px' }">
        <header class="flex items-baseline gap-4">
            <h1 class="rank-title">{{ heading }}</h1>
            <span class="subtitle font-rodin">DIFFICULTY RANKING</span>
            <div class="flex-1 h-px bg-white/20"></div>
            <span class="count-chip">{{ rows.length }} CHARTS</span>
        </header>

        <!-- 每组共用一个横向优先的网格，末行不足时自然留空。 -->
        <section v-for="group in groups" :key="group.start" class="rank-group">
            <div v-for="col in colCount" :key="col" class="rank-head">
                <span v-if="col === 1 && groups.length > 1" class="group-range">
                    #{{ group.start }} – #{{ group.end }}
                </span>
                <span v-else>#</span>
                <span class="head-song">曲目</span>
                <span class="center">类型</span>
                <span class="center">难度</span>
                <span v-if="dsQ == null" class="right">定数</span>
                <span class="right">{{ valueHead }}</span>
            </div>
            <div v-for="(r, i) in group.items" :key="r.songId + '-' + r.li" class="rank-row"
                 :class="{ 'mai-accent-rail': r.rank <= 3, 'top-ten': r.rank <= 10,
                           'row-break': i >= 5 * colCount && Math.floor(i / colCount) % 5 === 0 }"
                 :style="r.rank <= 3 ? { '--rail-color': medals[r.rank - 1] } : undefined">
                <span class="rr-rank">#{{ r.rank }}</span>
                <img :src="coverSrcOf(r.songId)" @error="onCoverErr" alt="" class="rr-cover">
                <span class="rr-title" :class="{ 'font-rodin': !useYaHei(r.title) }">{{ r.title }}</span>
                <span class="rr-type" :class="{ dx: r.type === 'DX' }">{{ r.type }}</span>
                <span class="center rr-diff font-rodin" :style="{ color: DIFF_COLORS[Math.min(r.li, 4)] }">
                    {{ DIFF_ABBR[Math.min(r.li, 4)] }}
                </span>
                <span v-if="dsQ == null" class="right rr-ds">{{ r.ds.toFixed(1) }}</span>
                <span class="right rr-val" :class="{ missing: r.value === '—' }">{{ r.value }}</span>
            </div>
        </section>

        <footer class="mt-5 flex items-baseline justify-between gap-6">
            <div class="foot-note">数据来源：水鱼查分器 · 排序依据：{{ legend }}</div>
            <span class="footer-text">MARISA BOT · DIFFICULTY RANKING</span>
        </footer>
    </MaiCardShell>

    <div v-else-if="loaded" class="mai-curve-rank mai-card w-[840px] px-12 py-10 antialiased">
        <div class="text-[26px] font-bold">该范围内暂无数据</div>
        <div class="mt-3 text-[16px] text-white/60">数据覆盖 Lv11 及以上的常规谱面，宴会场谱面与收录后新增的曲目暂不支持。</div>
    </div>
</template>

<script setup lang="ts">
import {computed, ref} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {DIFF_COLORS, coverSrcOf, COVER_FALLBACK, bgKeyOf, tallCardBackground} from '@/components/maimai/utils/song_card'
import MaiCardShell from '@/components/maimai/MaiCardShell.vue'

interface RankChart {
    li: number; ds: number; kind: string; pooled: number | null
    band_pct: number | null; n: number
    score_rank: { rank: number; of: number } | null
}
interface RankSong { title: string; type: string; charts: RankChart[] }

const DIFF_ABBR = ['BSC', 'ADV', 'EXP', 'MAS', 'ReM']

const route = useRoute()
const db = ref<Record<string, RankSong> | null>(null)
const loaded = ref(false)

axios.get('/assets/maimai/difficulty_curves.json')
    .then(res => { db.value = res.data })
    .catch(() => { db.value = null })
    .finally(() => { loaded.value = true })

// 查询模式：?level=13+（官方等级，x.0-.5 = N / x.6-.9 = N+）或 ?ds=14.7（同定数组）
const levelQ = computed(() => typeof route.query.level === 'string' ? route.query.level : null)
const dsQ = computed(() => typeof route.query.ds === 'string' ? Number(route.query.ds) : null)

function inScope(ds: number): boolean {
    const key = Math.round(ds * 10)
    if (dsQ.value != null) return key === Math.round(dsQ.value * 10)
    if (!levelQ.value) return false
    const n = parseInt(levelQ.value)
    return levelQ.value.endsWith('+') ? key >= n * 10 + 6 && key <= n * 10 + 9
                                      : key >= n * 10 && key <= n * 10 + 5
}

interface Row {
    songId: number; title: string; type: string; li: number; ds: number
    pooled: number | null; band_pct: number | null; scoreRank: number
    rank: number; value: string
}

const ranking = computed(() => {
    const list: Omit<Row, 'rank' | 'value'>[] = []
    for (const [id, song] of Object.entries(db.value ?? {})) {
        for (const c of song.charts) {
            if (!inScope(c.ds)) continue
            list.push({songId: Number(id), title: song.title, type: song.type, li: c.li, ds: c.ds,
                       pooled: c.pooled, band_pct: c.band_pct, scoreRank: c.score_rank?.rank ?? 1e9})
        }
    }
    // 单曲卡的同定数排名优先，显示值仍由整组是否具备拟合定数决定。
    const fitted = list.length > 0 && list.every(r => r.pooled != null)
    const byRank = dsQ.value != null && list.every(r => r.scoreRank < 1e9)
    if (byRank) {
        list.sort((a, b) => a.scoreRank - b.scoreRank)
    } else if (fitted) {
        list.sort((a, b) => (b.ds + b.pooled!) - (a.ds + a.pooled!) || b.ds - a.ds)
    } else {
        list.sort((a, b) => (b.band_pct ?? -1) - (a.band_pct ?? -1))
    }
    const rows = list.map((r, i) => ({
        ...r, rank: i + 1,
        value: fitted ? (r.ds + r.pooled!).toFixed(2) : r.band_pct != null ? r.band_pct.toFixed(1) : '—',
    }))
    return {rows, fitted, byRank}
})

const rows = computed(() => ranking.value.rows)
const heading = computed(() => {
    const scope = dsQ.value != null ? '定数 ' + dsQ.value.toFixed(1) : '等级 ' + levelQ.value
    return scope + (ranking.value.fitted ? ' 拟合难度排名' : ' 难度排名')
})
const legend = computed(() => ranking.value.byRank ? '同定数难度排名'
    : ranking.value.fitted ? '综合拟合定数' : '同等级难度百分位')
const valueHead = computed(() => ranking.value.fitted ? '拟合定数' : '百分位')

const colCount = computed(() => rows.value.length > 240 ? 3 : rows.value.length > 80 ? 2 : 1)
const cardWidth = computed(() => [840, 840, 1000, 1400][colCount.value])
const rankWidth = computed(() => 12 + String(rows.value.length).length * 10)
const groups = computed(() => {
    const size = 20 * colCount.value
    return Array.from({length: Math.ceil(rows.value.length / size)}, (_, index) => {
        const offset = index * size
        const items = rows.value.slice(offset, offset + size)
        return {start: offset + 1, end: offset + items.length, items}
    })
})

const bgKey = bgKeyOf(3, false)
const accent = DIFF_COLORS[4]
const longBackground = tallCardBackground(bgKey, accent)
const medals = ['#ffda76', '#dee6fa', '#e9af89']

function useYaHei(text: string) {
    return /[\u3400-\u9fff]/.test(text) && !/[\u3040-\u30ff]/.test(text)
}

function onCoverErr(e: Event) {
    const img = e.target as HTMLImageElement
    if (!img.src.endsWith(COVER_FALLBACK)) img.src = COVER_FALLBACK
}
</script>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>

<style scoped lang="postcss">
.mai-curve-rank {
    --row-height: 40px;
    --row-gap: 5px;
    --cell-gap: 9px;
    --cover: 30px;
    --title-size: 16px;
    --rank-size: 16px;
    --value-size: 17px;
    --type-width: 30px;
    --diff-width: 40px;
    --ds-width: 38px;
    --value-width: 64px;
    --metrics: var(--ds-width) var(--value-width);
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-variant-numeric: tabular-nums;
}
.cols-2 {
    --row-height: 36px;
    --cell-gap: 6px;
    --cover: 28px;
    --title-size: 14px;
    --rank-size: 15px;
    --value-size: 15px;
    --type-width: 26px;
    --diff-width: 36px;
    --ds-width: 33px;
    --value-width: 56px;
}
.cols-3 {
    --row-height: 35px;
    --row-gap: 4px;
    --cell-gap: 5px;
    --cover: 26px;
    --title-size: 13.5px;
    --rank-size: 14px;
    --value-size: 14px;
    --type-width: 25px;
    --diff-width: 35px;
    --ds-width: 32px;
    --value-width: 52px;
}
.same-ds { --metrics: var(--value-width); }
.rank-title { font-weight: 900; font-size: 26px; text-shadow: 0 2px 4px #0006; white-space: nowrap; }
.subtitle, .count-chip { font-size: 14px; letter-spacing: .15em; color: #ffffffa8; white-space: nowrap; }
.count-chip { font-size: 16px; font-weight: 800; color: #ecd7ff; }

.rank-group {
    display: grid;
    grid-template-columns: repeat(var(--columns), minmax(0, 1fr));
    gap: var(--row-gap) 16px;
    margin-top: 18px;
}
.rank-head, .rank-row {
    display: grid;
    grid-template-columns: var(--rank-width) var(--cover) minmax(0, 1fr) var(--type-width) var(--diff-width) var(--metrics);
    gap: var(--cell-gap);
    align-items: center;
    padding: 0 9px 0 14px;
    white-space: nowrap;
    font-weight: 700;
}
.rank-head { height: 26px; font-size: 12px; color: #ffffffbe; }
.rank-head .head-song { grid-column: 3; }
.group-range { grid-column: span 2; font-size: 13px; color: #eddbff; }
.center { text-align: center; }
.right { text-align: right; }
.rank-row {
    height: var(--row-height);
    border-radius: 6px;
    background: #09051499;
    box-shadow: inset 0 -1px #ffffff0b;
}
.row-break { margin-top: 5px; box-shadow: 0 -1px #ffffff26; }
.rr-rank { font-size: var(--rank-size); color: #ffffffb5; }
.top-ten { background: linear-gradient(95deg, #ffffff0d, transparent), #0c0519ad; }
.top-ten .rr-rank { color: var(--rail-color, #fff); font-weight: 900; }
.rank-row.mai-accent-rail {
    --rail-top: 7px;
    --rail-bottom: 7px;
    --rail-width: 3px;
    background: linear-gradient(95deg, color-mix(in srgb, var(--rail-color) 19%, transparent), transparent 72%), #10091ecc;
}
.rr-cover { width: var(--cover); height: var(--cover); object-fit: cover; border-radius: 5px; box-shadow: 0 0 0 1px #ffffff38; }
.rr-title { min-width: 0; font-size: var(--title-size); text-overflow: ellipsis; overflow: hidden; }
.rr-type {
    font-size: 12px;
    line-height: 16px;
    text-align: center;
    color: #ffffffa8;
    border-radius: 4px;
    background: #ffffff0c;
}
.rr-type.dx { color: #ffce80; background: #ffb02c18; }
.rr-diff { font-size: 11.5px; }
.rr-ds { font-size: 14px; color: #ffffffb3; }
.rr-val { font: 900 var(--value-size) 'SEGA NewRodin', sans-serif; color: #e6c2ff; }
.rr-val.missing { color: #ffffff99; }
.foot-note, .footer-text { color: #ffffffa8; }
.footer-text { letter-spacing: .18em; }
</style>
