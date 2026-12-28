<template>
    <MaiCardShell v-if="data" class="value-analysis" :class="isGold ? 'gold' : 'water'" :bg-key="bgKey" :style="{ '--theme': accent }"
                  :accent="accent" :background="background" :width="1240" pad-bottom="pb-9">
        <header class="flex items-center gap-4">
            <h1>{{ title }}</h1>
            <span class="scope-chip truncate">{{ data.Scope }}</span>
            <div class="eyebrow">MAIMAI DX · VALUE ANALYSIS</div>
        </header>

        <section class="overview mt-6">
            <div class="player-panel">
                <div class="player-label">PLAYER</div>
                <div class="nickname truncate" :class="{ 'font-rodin': !useYaHei(data.Nickname) }">{{ data.Nickname }}</div>
                <div class="rating-row">
                    <span>DX RATING</span>
                    <strong>{{ data.PlayerRating }}</strong>
                </div>
                <div class="source-row">
                    <span class="source source-curve">CURVE {{ data.CurveCount }}</span>
                    <span class="source source-df">DF {{ data.DivingFishCount }}</span>
                </div>
            </div>

            <div class="mean-panel">
                <span>{{ isSingleChart ? '该谱面偏差' : '平均偏差' }}</span>
                <strong :style="{ color: deviationColor(stats.Mean) }">{{ signed(stats.Mean) }}</strong>
                <div class="coverage">
                    已分析 <b>{{ data.AnalyzedCount }}</b> / {{ data.SelectedCount }} 张
                    <span v-if="data.MissingCount">缺失 {{ data.MissingCount }}</span>
                </div>
            </div>

            <div v-if="isSingleChart" class="single-summary">
                <div v-if="singleItem" class="conversion">
                    <div>官方定数<strong>{{ singleItem.OfficialConstant.toFixed(1) }}</strong></div>
                    <span>→</span>
                    <div>拟合定数<strong>{{ singleItem.FittedConstant.toFixed(3) }}</strong></div>
                </div>
                <div>仅 1 张可拟合谱面，本结果只描述该谱面</div>
            </div>
            <div v-else class="stats-panel">
                <div v-if="interval" class="ci">
                    <div class="ci-head">
                        <span>平均偏差 Bootstrap 95% 置信区间</span>
                        <span class="mean-key" :style="{ '--mean-color': deviationColor(stats.Mean) }">均值</span>
                        <span>n={{ data.AnalyzedCount }}</span>
                    </div>
                    <div class="ci-body">
                        <strong>{{ signed(interval.low) }} ～ {{ signed(interval.high) }}</strong>
                        <div class="ci-axis" aria-hidden="true">
                            <div class="ci-span" :style="{ left: interval.left + '%', width: interval.width + '%' }"></div>
                            <div class="ci-mean" :style="{ left: interval.mean + '%', background: deviationColor(stats.Mean) }"></div>
                            <span class="ci-min">-{{ interval.limit }}</span>
                            <span class="ci-zero">0</span>
                            <span class="ci-max">+{{ interval.limit }}</span>
                        </div>
                    </div>
                </div>
                <div v-else class="sample-note">
                    <span>谱面数量较少（n={{ data.AnalyzedCount }}）</span>
                    <strong>暂不显示平均偏差 Bootstrap 95% 置信区间</strong>
                </div>
                <div class="distribution">
                    <div>中位数<strong>{{ signed(stats.Median) }}</strong></div>
                    <div>谱面间标准差<strong>{{ stats.StandardDeviation == null ? '—' : stats.StandardDeviation.toFixed(3) }}</strong></div>
                    <div>偏差范围<strong>{{ signed(stats.Minimum) }} ～ {{ signed(stats.Maximum) }}</strong></div>
                </div>
            </div>
        </section>

        <section v-if="data.TopCharts.length" class="mt-7">
            <div class="section-head">
                <h2>{{ isGold ? '最具含金量谱面' : '最水谱面' }} <span>TOP {{ data.TopCharts.length }}</span></h2>
                <div class="section-line"></div>
                <div>偏差 = 拟合定数 − 官方定数</div>
                <div class="scale">偏差条刻度 ±{{ barLimit.toFixed(1) }}</div>
            </div>

            <div class="rank-columns mt-4" :class="{ 'is-single-col': columns.length === 1 }">
                <div v-for="(column, columnIndex) in columns" :key="columnIndex" class="rank-column">
                    <article v-for="(item, rowIndex) in column" :key="`${item.SongId}-${item.LevelIndex}`"
                             class="rank-row" :class="{ leading: columnIndex === 0 && rowIndex < 3 }">
                        <div class="position">{{ columnIndex * 5 + rowIndex + 1 }}</div>
                        <img :src="coverSrcOf(item.SongId)" @error="onCoverError" alt="" class="cover">
                        <div class="song-info">
                            <div class="song-title truncate" :class="{ 'font-rodin': !useYaHei(item.Title) }">{{ item.Title }}</div>
                            <div class="tags">
                                <span :style="{ color: DIFF_COLORS[Math.min(item.LevelIndex, 4)] }">
                                    {{ DIFF_ABBR[Math.min(item.LevelIndex, 4)] }}
                                </span>
                                <span class="type-badge" :class="{ dx: item.Type === 'DX' }">{{ item.Type }}</span>
                            </div>
                            <div class="fit-row">
                                <span>{{ item.OfficialConstant.toFixed(1) }}</span>
                                <span class="arrow">→</span>
                                <b>{{ item.FittedConstant.toFixed(3) }}</b>
                            </div>
                            <div class="delta" :style="{ color: deviationColor(item.Deviation) }">
                                <strong>{{ signed(item.Deviation) }}</strong>
                                <div class="track" aria-hidden="true"><i :style="barStyle(item.Deviation)"></i></div>
                            </div>
                            <div class="score-row">
                                <span>{{ item.Achievement.toFixed(4) }}%</span>
                                <span>Ra {{ item.Rating }}</span>
                                <span class="source" :class="item.Source === 'curve' ? 'source-curve' : 'source-df'">
                                    {{ item.Source === 'curve' ? 'CURVE' : 'DF' }}
                                </span>
                            </div>
                            <div class="icons">
                                <img :src="rankIcon(item.AchievementRank)" :alt="item.AchievementRank" class="rank-icon">
                                <img v-if="item.Fc" :src="`/assets/maimai/pic/icon_${item.Fc}.png`" :alt="item.Fc" class="status-icon">
                            </div>
                        </div>
                    </article>
                </div>
            </div>
        </section>

        <footer class="mt-7 flex items-baseline justify-between gap-6">
            <span>拟合来源：优先使用 MAI CURVE，数据缺失时使用 DIVING-FISH CHART STATS</span>
            <strong>MARISA BOT · VALUE ANALYSIS</strong>
        </footer>
    </MaiCardShell>

    <div v-else-if="loaded" class="value-analysis mai-card w-[900px] px-12 py-10 antialiased">
        <div class="text-[26px] font-bold">分析数据加载失败</div>
    </div>
</template>

<script setup lang="ts">
import {computed, nextTick, ref} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {context_get} from '@/GlobalVars'
import {bgKeyOf, coverSrcOf, COVER_FALLBACK, DIFF_COLORS} from '@/components/maimai/utils/song_card'
import MaiCardShell from '@/components/maimai/MaiCardShell.vue'

interface AnalysisStatistics {
    Mean: number
    MeanCiLow: number | null
    MeanCiHigh: number | null
    Median: number
    StandardDeviation: number | null
    Minimum: number
    Maximum: number
}

interface AnalysisItem {
    SongId: number
    Title: string
    Type: string
    LevelIndex: number
    Level: string
    Achievement: number
    AchievementRank: string
    Rating: number
    DxScore: number
    Fc: string
    Fs: string
    OfficialConstant: number
    FittedConstant: number
    Deviation: number
    Source: 'curve' | 'divingFish'
}

interface AnalysisData {
    Mode: 'gold' | 'water'
    Nickname: string
    PlayerRating: number
    Scope: string
    SelectedCount: number
    AnalyzedCount: number
    CurveCount: number
    DivingFishCount: number
    MissingCount: number
    Statistics: AnalysisStatistics
    TopCharts: AnalysisItem[]
}

const DEMO_GOLD: AnalysisData = {
    Mode: 'gold',
    Nickname: '魔理沙 ★ Marisa',
    PlayerRating: 16128,
    Scope: 'B50 全部谱面',
    SelectedCount: 50,
    AnalyzedCount: 48,
    CurveCount: 41,
    DivingFishCount: 7,
    MissingCount: 2,
    Statistics: {
        Mean: 0.214,
        MeanCiLow: 0.132,
        MeanCiHigh: 0.296,
        Median: 0.185,
        StandardDeviation: 0.312,
        Minimum: -0.340,
        Maximum: 0.892,
    },
    TopCharts: [
        {SongId: 11799, Title: 'PANDORA PARADOXXX', Type: 'SD', LevelIndex: 4, Level: '15', Achievement: 100.5180, AchievementRank: 'sss+', Rating: 337, DxScore: 3421, Fc: 'fc', Fs: '', OfficialConstant: 14.9, FittedConstant: 15.792, Deviation: 0.892, Source: 'curve'},
        {SongId: 11805, Title: '系ぎて', Type: 'DX', LevelIndex: 3, Level: '14+', Achievement: 100.6214, AchievementRank: 'sss+', Rating: 328, DxScore: 3120, Fc: 'fcp', Fs: '', OfficialConstant: 14.6, FittedConstant: 15.245, Deviation: 0.645, Source: 'curve'},
        {SongId: 11663, Title: 'Solips', Type: 'DX', LevelIndex: 4, Level: '14+', Achievement: 100.5042, AchievementRank: 'sss+', Rating: 330, DxScore: 2980, Fc: '', Fs: '', OfficialConstant: 14.7, FittedConstant: 15.286, Deviation: 0.586, Source: 'curve'},
        {SongId: 11538, Title: 'QZKago Requiem', Type: 'SD', LevelIndex: 3, Level: '14+', Achievement: 100.4125, AchievementRank: 'sss', Rating: 318, DxScore: 2875, Fc: 'ap', Fs: '', OfficialConstant: 14.6, FittedConstant: 15.104, Deviation: 0.504, Source: 'divingFish'},
        {SongId: 11746, Title: 'Λzure Vixen', Type: 'DX', LevelIndex: 3, Level: '14', Achievement: 100.6845, AchievementRank: 'sss+', Rating: 324, DxScore: 2740, Fc: 'fc', Fs: '', OfficialConstant: 14.4, FittedConstant: 14.861, Deviation: 0.461, Source: 'curve'},
        {SongId: 834, Title: 'U&iVERSE -銀河商店街-', Type: 'SD', LevelIndex: 3, Level: '14', Achievement: 100.8920, AchievementRank: 'sss+', Rating: 317, DxScore: 2630, Fc: 'app', Fs: '', OfficialConstant: 14.1, FittedConstant: 14.518, Deviation: 0.418, Source: 'curve'},
        {SongId: 11619, Title: 'Sage', Type: 'DX', LevelIndex: 3, Level: '14', Achievement: 100.5410, AchievementRank: 'sss+', Rating: 321, DxScore: 2510, Fc: '', Fs: '', OfficialConstant: 14.3, FittedConstant: 14.688, Deviation: 0.388, Source: 'divingFish'},
        {SongId: 11526, Title: 'Transcend Lights', Type: 'DX', LevelIndex: 2, Level: '13+', Achievement: 100.7100, AchievementRank: 'sss+', Rating: 313, DxScore: 2390, Fc: 'fcp', Fs: '', OfficialConstant: 13.9, FittedConstant: 14.242, Deviation: 0.342, Source: 'curve'},
        {SongId: 11451, Title: 'raputa', Type: 'DX', LevelIndex: 3, Level: '14+', Achievement: 100.3810, AchievementRank: 'sss', Rating: 316, DxScore: 2890, Fc: '', Fs: '', OfficialConstant: 14.6, FittedConstant: 14.915, Deviation: 0.315, Source: 'curve'},
        {SongId: 11221, Title: 'World Vanquisher', Type: 'SD', LevelIndex: 3, Level: '14', Achievement: 100.5200, AchievementRank: 'sss+', Rating: 319, DxScore: 2610, Fc: 'fc', Fs: '', OfficialConstant: 14.2, FittedConstant: 14.489, Deviation: 0.289, Source: 'divingFish'},
    ],
}

const DEMO_WATER: AnalysisData = {
    ...DEMO_GOLD,
    Mode: 'water',
    Statistics: {
        Mean: -0.268,
        MeanCiLow: -0.352,
        MeanCiHigh: -0.184,
        Median: -0.241,
        StandardDeviation: 0.284,
        Minimum: -0.785,
        Maximum: 0.190,
    },
    TopCharts: DEMO_GOLD.TopCharts.map((item, idx) => {
        const dev = Number((-0.785 + idx * 0.056).toFixed(3))
        return {
            ...item,
            FittedConstant: Number((item.OfficialConstant + dev).toFixed(3)),
            Deviation: dev,
        }
    }),
}

const route = useRoute()
const data = ref<AnalysisData | null>(null)
const loaded = ref(false)

async function init() {
    try {
        if ('demo' in route.query) {
            const mode = typeof route.query.demo === 'string' ? route.query.demo.toLowerCase() : ''
            const demoPayload = mode === 'water' ? DEMO_WATER : DEMO_GOLD
            data.value = demoPayload
            await nextTick()
            await preload(demoPayload)
            return
        }

        const response = await axios.get(context_get, {params: {id: route.query.id, name: 'analysis'}})
        const payload = (typeof response.data === 'string' ? JSON.parse(response.data) : response.data) as AnalysisData
        data.value = payload
        await nextTick()
        await preload(payload)
    } catch {
        data.value = null
    } finally {
        loaded.value = true
    }
}

init()

const stats = computed(() => data.value!.Statistics)
const isGold = computed(() => data.value?.Mode === 'gold')
const isSingleChart = computed(() => data.value?.AnalyzedCount === 1)
const singleItem = computed(() => data.value?.TopCharts[0])
const title = computed(() => isGold.value ? '含金量分析' : '水分分析')
const GOLD = '#f5c451', WATER = '#5ed4ff'
const ZERO_THRESHOLD = 0.0005
const accent = computed(() => isGold.value ? GOLD : WATER)
const background = computed(() => isGold.value
    ? 'linear-gradient(168deg, #281523, #180f20 55%, #0c0811)'
    : 'linear-gradient(168deg, #111d38, #0c1529 55%, #080c18)')

// 以 0 为中心，按 0.2 的步长向外取整，覆盖区间和均值。
const interval = computed(() => {
    const {MeanCiLow: low, MeanCiHigh: high, Mean: mean} = stats.value
    if (isSingleChart.value || low == null || high == null) return null
    const max = Math.max(Math.abs(low), Math.abs(high), Math.abs(mean))
    const limit = Math.max(1, Math.ceil(max * 5)) / 5
    const position = (value: number) => 50 + 50 * (value / limit)
    return {low, high, limit: limit.toFixed(1), left: position(low), width: position(high) - position(low), mean: position(mean)}
})

// 所有谱面共用对称刻度；超出 ±1 时以 0.1 为单位向外扩展。
const barLimit = computed(() => {
    const max = Math.max(1, Math.abs(stats.value.Minimum), Math.abs(stats.value.Maximum),
        ...data.value!.TopCharts.map(item => Math.abs(item.Deviation)))
    return Math.ceil(max * 10) / 10
})

function barStyle(value: number) {
    const width = Math.abs(value) < ZERO_THRESHOLD ? 0 : 50 * Math.abs(value) / barLimit.value
    return {left: (value < 0 ? 50 - width : 50) + '%', width: width + '%'}
}

function useYaHei(text: string) {
    return /[\u3400-\u9fff]/.test(text) && !/[\u3040-\u30ff]/.test(text)
}

const bgKey = bgKeyOf(3, false)
const columns = computed(() => {
    const charts = data.value!.TopCharts
    return charts.length > 5 ? [charts.slice(0, 5), charts.slice(5, 10)] : [charts]
})
const DIFF_ABBR = ['BSC', 'ADV', 'EXP', 'MAS', 'ReM']

function signed(value: number): string {
    if (Math.abs(value) < ZERO_THRESHOLD) return '±0.000'
    return `${value > 0 ? '+' : ''}${value.toFixed(3)}`
}

function deviationColor(value: number): string {
    if (Math.abs(value) < ZERO_THRESHOLD) return '#d9dce8'
    return value > 0 ? GOLD : WATER
}

function rankIcon(rank: string): string {
    return `/assets/maimai/pic/rank_${rank.toLowerCase().replace('+', 'p')}.png`
}

function onCoverError(event: Event) {
    const image = event.target as HTMLImageElement
    if (!image.src.endsWith(COVER_FALLBACK)) image.src = COVER_FALLBACK
}

async function preload(payload: AnalysisData) {
    const assets = new Set<string>()
    for (const item of payload.TopCharts) {
        assets.add(coverSrcOf(item.SongId))
        assets.add(rankIcon(item.AchievementRank))
        if (item.Fc) assets.add(`/assets/maimai/pic/icon_${item.Fc}.png`)
    }

    await Promise.allSettled([
        document.fonts.load("700 18px 'Torus'"),
        document.fonts.load("900 18px 'SEGA NewRodin'"),
        document.fonts.load("900 40px 'Microsoft YaHei'"),
        ...Array.from(assets, source => new Promise<void>(resolve => {
            const image = new Image()
            image.onload = () => resolve()
            image.onerror = () => resolve()
            image.src = source
        })),
    ])
}
</script>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>

<style scoped lang="postcss">
.value-analysis {
    --tint: color-mix(in srgb, var(--theme) 12%, transparent);
    --border: color-mix(in srgb, var(--theme) 22%, transparent);
    font-family: 'Torus', 'Microsoft YaHei', sans-serif;
    font-variant-numeric: tabular-nums;
    font-weight: 700;
}
.gold { --highlight: #ffe3a0; }
.water { --highlight: #aceeff; }
h1, h2 { font-family: 'Microsoft YaHei', sans-serif; font-weight: 900; white-space: nowrap; }
h1 { font-size: 36px; letter-spacing: .02em; text-shadow: 0 3px 8px #0007; }
.scope-chip {
    padding: 4px 15px 6px;
    font-size: 15px;
    border-radius: 999px;
    color: var(--highlight);
    border: 1px solid var(--border);
    background: var(--tint);
}
.eyebrow, .player-label { font-size: 14px; letter-spacing: .18em; color: #ffffffad; }
.eyebrow { margin-left: auto; white-space: nowrap; color: var(--highlight); }

.overview {
    display: grid;
    grid-template-columns: 288px 318px minmax(0, 1fr);
    gap: 16px;
    min-height: 204px;
    font-size: 15px;
    color: #ffffffc9;
}
.overview > div {
    display: flex;
    flex-direction: column;
    justify-content: space-between;
    padding: 20px 22px;
    border-radius: 18px;
    background: #05071285;
    border: 1px solid #ffffff21;
}
.overview strong { display: block; white-space: nowrap; color: #fff; font-size: 23px; line-height: 1.25; }
.nickname { color: #fff; font-size: 26px; font-weight: 900; }
.rating-row { display: flex; justify-content: space-between; align-items: baseline; margin-top: 12px; font-size: 14px; letter-spacing: .06em; }
.rating-row strong { font-size: 28px; letter-spacing: 0; }
.source-row { display: flex; gap: 8px; }
.source {
    padding: 2px 8px;
    border-radius: 6px;
    border: 1px solid;
    line-height: 1.2;
    font-size: 13px;
    white-space: nowrap;
}
.source-curve { color: #e1c9f6; border-color: #d7acf64d; background: #b885ed16; }
.source-df { color: #d2dced; border-color: #c7d0e63d; background: #b0bfdf16; }
.overview .mean-panel {
    text-align: center;
    padding-block: 24px;
    font-size: 17px;
    color: #fff;
    border-color: var(--border);
    background: radial-gradient(ellipse at 50% 38%, var(--tint), transparent 80%), #ffffff08;
}
.mean-panel strong { font: 900 50px/1.2 'SEGA NewRodin', sans-serif; text-shadow: 0 0 20px color-mix(in srgb, currentColor 16%, transparent); }
.coverage { font-size: 15px; color: #ffffffc4; }
.coverage b { font-size: 20px; color: white; }
.coverage span { margin-left: 10px; padding-left: 13px; border-left: 1px solid #ffffff40; }
.overview .single-summary { justify-content: center; gap: 22px; text-align: center; }
.conversion { display: flex; align-items: center; justify-content: center; gap: 32px; }
.conversion strong { margin-top: 5px; font-size: 30px; }
.conversion > span { font-size: 26px; color: var(--highlight); }
.ci-head, .ci-body { display: flex; align-items: center; gap: 18px; }
.mean-key { display: flex; align-items: center; gap: 6px; margin-left: auto; }
.mean-key::before { content: ''; width: 8px; height: 8px; border-radius: 50%; background: var(--mean-color); }
.ci-body { margin-top: 10px; gap: 12px; flex-wrap: wrap; padding-bottom: 30px; }
.ci-axis { position: relative; flex: none; width: 240px; margin-left: auto; height: 2px; background: #ffffff3d; }
.ci-axis::before, .ci-span::before, .ci-span::after {
    content: '';
    position: absolute;
    top: 50%;
    width: 2px;
    height: 16px;
    background: currentColor;
    transform: translate(-50%, -50%);
}
.ci-axis::before { left: 50%; height: 24px; color: #ffffffa8; }
.ci-axis span { position: absolute; top: 12px; font-size: 11px; }
.ci-min { left: 0; }
.ci-axis .ci-zero { left: 50%; transform: translateX(-50%); font-size: 12px; }
.ci-max { right: 0; }
.ci-span { position: absolute; top: -1px; height: 4px; background: currentColor; color: #e6e3f5; }
.ci-span::before { left: 0; }
.ci-span::after { left: 100%; }
.ci-mean {
    position: absolute;
    top: 50%;
    transform: translate(-50%, -50%);
    width: 13px;
    height: 13px;
    border: 2px solid #110f1a;
    border-radius: 50%;
}
.sample-note strong { font-size: 18px; margin-top: 8px; }
.distribution {
    display: grid;
    grid-template-columns: 1fr 1.3fr auto;
    gap: 14px;
    padding-top: 13px;
    border-top: 1px solid #ffffff24;
    font-size: 14px;
}
.distribution strong { margin-top: 5px; font-size: 22px; }

.section-head { display: flex; align-items: center; gap: 16px; color: #ffffffbf; font-size: 15px; }
h2 { font-size: 22px; color: #fff; }
h2 span { font: 800 21px 'Torus', sans-serif; margin-left: 4px; color: var(--highlight); }
.section-line { height: 2px; flex: 1; background: linear-gradient(90deg, var(--border), #ffffff18); }
.scale { padding-left: 16px; border-left: 1px solid #ffffff38; }

.rank-columns { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 16px; }
.rank-column { display: flex; flex-direction: column; gap: 11px; }
.rank-row {
    position: relative;
    display: flex;
    align-items: center;
    gap: 14px;
    min-height: 124px;
    padding: 11px 16px 11px 46px;
    overflow: hidden;
    border: 1px solid #ffffff20;
    border-radius: 16px;
    background: #04061091;
    white-space: nowrap;
}
.position {
    position: absolute;
    inset: 0 auto 0 0;
    width: 40px;
    display: grid;
    place-items: center;
    background: linear-gradient(90deg, var(--tint), transparent);
    color: #ffffffba;
    font-size: 18px;
}
.leading { border-color: var(--border); }
.leading .position { color: var(--highlight); font-size: 22px; font-weight: 900; background: linear-gradient(90deg, var(--border), transparent); }
.cover {
    width: 86px;
    height: 86px;
    flex-shrink: 0;
    object-fit: cover;
    border-radius: 12px;
    box-shadow: 0 0 0 1px #ffffff38, 0 7px 18px #0005;
}
.song-info {
    flex: 1;
    min-width: 0;
    display: grid;
    grid-template-columns: auto minmax(0, 1fr) 136px;
    grid-template-areas: "title title title" "tags fit delta" "score score icons";
    align-items: center;
    gap: 4px 12px;
}
.song-title { grid-area: title; font-size: 18px; font-weight: 900; }
.tags, .fit-row, .score-row, .icons { display: flex; align-items: center; gap: 8px; }
.tags { grid-area: tags; font-size: 14px; font-weight: 900; }
.type-badge { padding: 1px 6px; font-size: 13px; color: #ffffffce; border: 1px solid #ffffff40; border-radius: 5px; line-height: 1.25; }
.type-badge.dx { color: #f5d7a4; border-color: #ffc47052; }
.fit-row { grid-area: fit; color: #ffffffbc; font-size: 17px; }
.fit-row b { color: #fff; font-size: 18px; }
.arrow { color: #ffffff99; }
.delta { grid-area: delta; text-align: right; padding-bottom: 3px; }
.delta strong { display: block; font: 900 25px/1.2 'SEGA NewRodin', sans-serif; }
.track { position: relative; height: 6px; border-radius: 3px; margin-top: 6px; background: #ffffff1c; }
.track i { position: absolute; inset-block: 0; background: currentColor; border-radius: 3px; }
.track::after {
    content: '';
    position: absolute;
    left: calc(50% - 1px);
    top: -3px;
    width: 2px;
    height: 12px;
    background: #eceaf5;
    border-radius: 1px;
}
.score-row { grid-area: score; gap: 12px; font-size: 15px; color: #ffffffc4; }
.icons { grid-area: icons; justify-content: flex-end; gap: 10px; }
.rank-icon, .status-icon { width: auto; height: 22px; object-fit: contain; }

.is-single-col { grid-template-columns: minmax(0, 1fr); }
.is-single-col .song-info {
    grid-template-columns: minmax(0, 1fr) 170px 208px 88px;
    grid-template-areas: "title tags delta icons" "score fit delta icons";
    gap: 12px 24px;
}
.is-single-col .song-title { font-size: 20px; }
.is-single-col .delta strong { font-size: 28px; }
.is-single-col .track { margin-top: 10px; }

footer { font-size: 14px; color: #ffffffa6; }
footer strong { font-size: 13px; letter-spacing: .18em; white-space: nowrap; }
</style>
