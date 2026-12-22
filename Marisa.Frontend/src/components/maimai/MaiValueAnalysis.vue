<template>
    <MaiCardShell v-if="data" class="value-analysis" :bg-key="bgKey" :accent="accent" :width="1240" pad-bottom="pb-9">
        <header>
            <div>
                <div class="eyebrow">MAIMAI <span class="dx-label">DX</span> · VALUE ANALYSIS</div>
                <div class="mt-2 flex items-center gap-4">
                    <h1>{{ title }}</h1>
                    <span class="scope-chip">{{ data.Scope }}</span>
                </div>
            </div>
        </header>

        <section class="overview mt-6">
            <div class="player-panel">
                <div class="player-label">PLAYER</div>
                <div class="nickname">{{ data.Nickname }}</div>
                <div class="rating-row">
                    <span>DX RATING</span>
                    <strong>{{ data.PlayerRating }}</strong>
                </div>
                <div class="source-row">
                    <span class="source source-curve">CURVE {{ data.CurveCount }}</span>
                    <span class="source source-df">DF {{ data.DivingFishCount }}</span>
                    <span v-if="data.MissingCount" class="source source-missing">缺失 {{ data.MissingCount }}</span>
                </div>
            </div>

            <div class="stats-grid">
                <div class="stat-card">
                    <span>已分析谱面</span>
                    <strong>{{ data.AnalyzedCount }}<small>/{{ data.SelectedCount }}</small></strong>
                </div>
                <div class="stat-card featured">
                    <span>{{ isSingleChart ? '该谱面偏差' : '平均偏差' }}</span>
                    <strong :style="{ color: deviationColor(stats.Mean) }">{{ signed(stats.Mean) }}</strong>
                </div>
                <div class="stat-card wide">
                    <template v-if="confidenceInterval">
                        <span>平均偏差 Bootstrap 95% 置信区间（n={{ data.AnalyzedCount }}）</span>
                        <strong>{{ confidenceInterval }}</strong>
                    </template>
                    <template v-else>
                        <span>{{ isSingleChart ? '仅 1 张可拟合谱面' : `谱面数量较少（n=${data.AnalyzedCount}）` }}</span>
                        <strong class="sample-note">{{ isSingleChart ? '本结果只描述该谱面' : '暂不显示 95% 区间' }}</strong>
                    </template>
                </div>
                <div class="stat-card">
                    <span>中位数</span>
                    <strong>{{ signed(stats.Median) }}</strong>
                </div>
                <div class="stat-card">
                    <span>谱面间标准差</span>
                    <strong>{{ stats.StandardDeviation == null ? '—' : stats.StandardDeviation.toFixed(3) }}</strong>
                </div>
                <div class="stat-card wide">
                    <span>偏差范围</span>
                    <strong>{{ signed(stats.Minimum) }} ～ {{ signed(stats.Maximum) }}</strong>
                </div>
            </div>
        </section>

        <section class="mt-7">
            <div class="section-head">
                <div class="section-title">{{ listTitle }}</div>
                <div class="section-line"></div>
                <div class="section-note">偏差 = 拟合定数 − 官方定数</div>
            </div>

            <div class="rank-columns mt-4" :class="{ 'is-single-col': columns.length === 1 }">
                <div v-for="(column, columnIndex) in columns" :key="columnIndex" class="rank-column">
                    <article v-for="(item, rowIndex) in column" :key="`${item.SongId}-${item.LevelIndex}`" class="rank-row">
                        <div class="position">{{ columnIndex * 5 + rowIndex + 1 }}</div>
                        <img :src="coverSrcOf(item.SongId)" @error="onCoverError" alt="" class="cover">
                        <div class="song-info">
                            <div class="song-top">
                                <span class="difficulty" :style="{ color: DIFF_COLORS[Math.min(item.LevelIndex, 4)] }">
                                    {{ DIFF_ABBR[Math.min(item.LevelIndex, 4)] }}
                                </span>
                                <span class="type-badge" :class="item.Type === 'DX' ? 'type-dx' : 'type-sd'">{{ item.Type }}</span>
                                <span class="song-title">{{ item.Title }}</span>
                                <span class="source" :class="item.Source === 'curve' ? 'source-curve' : 'source-df'">
                                    {{ item.Source === 'curve' ? 'CURVE' : 'DF' }}
                                </span>
                            </div>
                            <div class="fit-row">
                                <span>{{ item.OfficialConstant.toFixed(1) }}</span>
                                <span class="arrow">→</span>
                                <span>{{ item.FittedConstant.toFixed(3) }}</span>
                                <strong :style="{ color: deviationColor(item.Deviation) }">{{ signed(item.Deviation) }}</strong>
                            </div>
                            <div class="score-row">
                                <span>{{ item.Achievement.toFixed(4) }}%</span>
                                <span>Ra {{ item.Rating }}</span>
                                <img :src="rankIcon(item.AchievementRank)" alt="" class="rank-icon">
                                <img v-if="item.Fc" :src="`/assets/maimai/pic/icon_${item.Fc}.png`" alt="" class="status-icon">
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

    <div v-else-if="loaded" class="mai-card w-[900px] px-12 py-10 antialiased">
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
const confidenceInterval = computed(() => {
    const current = stats.value
    return current.MeanCiLow == null || current.MeanCiHigh == null
        ? null
        : `${signed(current.MeanCiLow)} ～ ${signed(current.MeanCiHigh)}`
})
const title = computed(() => isGold.value ? '含金量分析' : '水分分析')
const listTitle = computed(() =>
    `${isGold.value ? '最具含金量谱面' : '最水谱面'}TOP${data.value?.TopCharts.length ?? 0}`)
const accent = computed(() => isGold.value ? '#f5c451' : '#5ed4ff')
const bgKey = bgKeyOf(3, false)
const columns = computed(() => {
    const charts = data.value!.TopCharts
    return charts.length > 5 ? [charts.slice(0, 5), charts.slice(5, 10)] : [charts]
})
const DIFF_ABBR = ['BSC', 'ADV', 'EXP', 'MAS', 'ReM']

function signed(value: number): string {
    if (Math.abs(value) < 0.0005) return '±0.000'
    return `${value > 0 ? '+' : ''}${value.toFixed(3)}`
}

function deviationColor(value: number): string {
    if (Math.abs(value) < 0.0005) return '#d9dce8'
    return value > 0 ? '#f5c451' : '#5ed4ff'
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
.value-analysis { color: #fff; }
.eyebrow { font-family: 'Torus',sans-serif; font-size: 15px; font-weight: 800; letter-spacing: 0.24em; color: rgba(255,255,255,0.62); }
.dx-label { display: inline-block; letter-spacing: 0.08em; vertical-align: baseline; }
h1 { font-family: 'Microsoft YaHei',sans-serif; font-size: 40px; font-weight: 900; letter-spacing: 0.02em; text-shadow: 0 3px 8px rgba(0,0,0,0.48); }
.scope-chip { padding: 5px 16px; border: 1px solid rgba(255,255,255,0.24); border-radius: 9999px; background: rgba(255,255,255,0.1); font-family: 'Torus','Microsoft YaHei',sans-serif; font-size: 15px; font-weight: 800; }
.overview { display: flex; gap: 18px; }
.player-panel { width: 320px; min-height: 204px; padding: 20px 22px; border: 1px solid rgba(255,255,255,0.14); border-radius: 18px; background: rgba(5,7,18,0.52); display: flex; flex-direction: column; justify-content: space-between; }
.player-label { font-family: 'Torus',sans-serif; font-size: 14px; font-weight: 800; letter-spacing: 0.2em; color: rgba(255,255,255,0.62); }
.nickname { margin-top: 6px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-family: 'Microsoft YaHei','SEGA NewRodin',sans-serif; font-size: 28px; font-weight: 900; }
.rating-row { display: flex; align-items: baseline; justify-content: space-between; margin-top: 12px; color: rgba(255,255,255,0.68); font-family: 'Torus',sans-serif; font-size: 14px; font-weight: 800; letter-spacing: 0.08em; }
.rating-row strong { color: #fff; font-size: 30px; letter-spacing: 0; font-variant-numeric: tabular-nums; }
.source-row { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 14px; }
.source { display: inline-flex; align-items: center; padding: 2px 9px; border: 1px solid; border-radius: 9999px; font-family: 'Torus','Microsoft YaHei',sans-serif; font-size: 14px; font-weight: 900; line-height: 1.25; letter-spacing: 0.03em; white-space: nowrap; }
.source-curve { color: #ecd4ff; border-color: rgba(218,170,255,0.52); background: rgba(140,70,200,0.24); }
.source-df { color: #9eedff; border-color: rgba(94,212,255,0.52); background: rgba(20,130,180,0.24); }
.source-missing { color: #ffc2c2; border-color: rgba(255,120,120,0.5); background: rgba(170,50,50,0.24); }

.stats-grid { flex: 1; display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 12px; }
.stat-card { min-height: 98px; padding: 15px 16px; border: 1px solid rgba(255,255,255,0.12); border-radius: 14px; background: rgba(5,7,18,0.44); display: flex; flex-direction: column; justify-content: space-between; }
.stat-card.wide { grid-column: span 2; }
.stat-card.featured { background: rgba(255,255,255,0.09); border-color: rgba(255,255,255,0.2); }
.stat-card span { display: block; font-family: 'Microsoft YaHei',sans-serif; font-size: 15px; font-weight: 700; line-height: 1.3; color: rgba(255,255,255,0.74); }
.stat-card.wide span { font-size: 14px; }
.stat-card strong { display: block; margin-top: 10px; font-family: 'Torus',sans-serif; font-size: 26px; line-height: 1.05; font-weight: 900; font-variant-numeric: tabular-nums; white-space: nowrap; }
.stat-card strong.sample-note { font-family: 'Microsoft YaHei',sans-serif; font-size: 19px; }
.stat-card small { margin-left: 4px; font-size: 16px; color: rgba(255,255,255,0.6); }

.section-head { display: flex; align-items: center; gap: 14px; }
.section-title { font-family: 'Microsoft YaHei',sans-serif; font-size: 22px; font-weight: 900; white-space: nowrap; }
.section-line { height: 2px; flex: 1; border-radius: 9999px; background: rgba(255,255,255,0.18); }
.section-note { font-family: 'Microsoft YaHei',sans-serif; font-size: 15px; font-weight: 700; color: rgba(255,255,255,0.68); white-space: nowrap; }
.rank-columns { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 16px; }
.rank-columns.is-single-col { grid-template-columns: minmax(0, 1fr); }
.rank-column { display: flex; flex-direction: column; gap: 11px; }
.rank-row { position: relative; display: flex; align-items: center; gap: 14px; min-height: 124px; padding: 13px 15px 13px 54px; overflow: hidden; border: 1px solid rgba(255,255,255,0.13); border-radius: 16px; background: rgba(4,6,16,0.56); }
.position { position: absolute; left: 0; top: 0; bottom: 0; width: 42px; display: flex; align-items: center; justify-content: center; background: rgba(255,255,255,0.08); font-family: 'Torus',sans-serif; font-size: 20px; font-weight: 900; color: rgba(255,255,255,0.8); }
.cover { width: 86px; height: 86px; flex: 0 0 86px; object-fit: cover; border-radius: 12px; box-shadow: 0 0 0 1px rgba(255,255,255,0.28), 0 7px 18px rgba(0,0,0,0.42); }
.song-info { min-width: 0; flex: 1; }
.song-top { display: flex; align-items: center; gap: 8px; min-width: 0; }
.difficulty { flex: 0 0 auto; font-family: 'Torus',sans-serif; font-size: 14px; font-weight: 900; }
.type-badge { flex: 0 0 auto; padding: 1px 7px; border: 1px solid; border-radius: 6px; font-family: 'Torus',sans-serif; font-size: 14px; font-weight: 900; line-height: 1.25; }
.type-dx { color: #ffca64; border-color: rgba(255,189,89,0.55); background: rgba(255,150,40,0.18); }
.type-sd { color: rgba(255,255,255,0.82); border-color: rgba(255,255,255,0.34); background: rgba(255,255,255,0.09); }
.song-title { min-width: 0; flex: 1; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-family: 'SEGA NewRodin','Microsoft YaHei',sans-serif; font-size: 18px; font-weight: 900; }
.fit-row { display: flex; align-items: baseline; gap: 8px; margin-top: 8px; font-family: 'Torus',sans-serif; font-size: 18px; font-weight: 800; font-variant-numeric: tabular-nums; }
.fit-row .arrow { color: rgba(255,255,255,0.54); }
.fit-row strong { margin-left: auto; font-size: 23px; }
.score-row { display: flex; align-items: center; gap: 12px; margin-top: 7px; font-family: 'Torus',sans-serif; font-size: 15px; font-weight: 700; color: rgba(255,255,255,0.78); font-variant-numeric: tabular-nums; }
.rank-icon { width: auto; height: 23px; margin-left: auto; object-fit: contain; }
.status-icon { width: auto; height: 23px; object-fit: contain; }

footer { font-family: 'Torus','Microsoft YaHei',sans-serif; font-size: 14px; font-weight: 700; color: rgba(255,255,255,0.62); }
footer strong { font-size: 14px; letter-spacing: 0.18em; white-space: nowrap; color: rgba(255,255,255,0.66); }
</style>
