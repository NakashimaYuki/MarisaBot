<template>
    <MaiCardShell v-if="song" class="mai-score" :bg-key="topKey" :accent="themeMain">
            <!-- ── top meta bar ── -->
            <MaiSongMetaBar :from="song.From" :type="song.Type" :song-id="song.Id"
                            :bpm="song.Bpm" :genre="song.Genre" :is-new="song.IsNew"/>

            <!-- ── cover + 标题（标题占满封面右侧整宽，曲师 + 玩家名同行） ── -->
            <div class="flex items-end gap-5 mt-7">
                <MaiCover :song-id="song.Id" :size="132" :frame-radius="22" :img-radius="16"/>
                <MaiSongHeading :title="song.Title" :artist="song.Artist" :max="84" :min="28"
                                :artist-size="20" :artist-top="12" :player="player.Nickname"/>
            </div>

            <!-- ── section tag ── -->
            <div class="flex items-center gap-4 mt-8 mb-4">
                <span class="section-tag">乐曲成绩</span>
                <span class="font-rodin text-[18px] tracking-[0.28em] text-white/85 whitespace-nowrap">SONG INFO</span>
                <div class="flex-1 h-[2px] rounded-full bg-white/25"></div>
            </div>

            <!-- ── 乐曲成绩表：左难度块 + 右侧单行平铺(列对齐) ── -->
            <div class="vc-tbl">
                <div class="vc-head">
                    <div class="vc-h-diff"></div>
                    <div class="vc-cells" :class="{ 'vc-cells--utg': isUtage }">
                        <div class="vc-h vc-h-c">达成率</div>
                        <div class="vc-h vc-h-c">评级</div>
                        <div v-if="!isUtage" class="vc-h vc-h-c">Ra</div>
                        <div class="vc-h vc-h-c">DX SCORE</div>
                        <div class="vc-h vc-h-c">DX%</div>
                        <div class="vc-h vc-h-c">DX星级</div>
                        <div class="vc-h vc-h-c">FC / FS</div>
                    </div>
                </div>
                <div v-for="c in charts" :key="c.LevelIndex" class="vc-row mai-accent-rail" :style="rowStyle(c.LevelIndex)">
                    <div class="vc-chip" :style="{ color: diffColor(c.LevelIndex), borderColor: diffColor(c.LevelIndex) }">
                        <span class="vc-chip-name" :style="isUtage ? { fontFamily: `'Microsoft YaHei', sans-serif` } : undefined">{{ diffName(c.LevelIndex) }}</span>
                        <span class="vc-chip-ds tabular-nums">{{ isUtage ? c.Level : c.Constant.toFixed(1) }}</span>
                    </div>
                    <div v-if="c.Played" class="vc-cells" :class="{ 'vc-cells--utg': isUtage }">
                        <div class="vc-ach tabular-nums"><span class="vc-ach-int">{{ achInt(c) }}</span>.{{ achDec(c) }}<span class="vc-ach-pct">%</span></div>
                        <div class="vc-cell vc-cell-c"><img :src="rankIcon(c)" alt="" :style="rankStyle(c)" class="vc-rank"></div>
                        <div v-if="!isUtage" class="vc-cell vc-cell-c vc-cell-ra tabular-nums">{{ c.Ra }}</div>
                        <div class="vc-cell vc-cell-c vc-cell-dx tabular-nums">{{ c.DxScore }}/{{ c.MaxDx }}</div>
                        <div class="vc-cell vc-cell-c vc-cell-rate tabular-nums">{{ dxRate(c) }}%</div>
                        <div class="vc-cell vc-cell-c"><img v-if="starN(c)" :src="starIcon(c)" alt="" class="vc-star"></div>
                        <div class="vc-cell vc-cell-mark">
                            <span class="vc-mslot"><img v-if="c.Fc" :src="fcIcon(c)" alt="" :style="markStyle(c.Fc)" class="vc-mark"></span>
                            <span class="vc-mslot"><img v-if="c.Fs" :src="fsIcon(c)" alt="" :style="markStyle(c.Fs)" class="vc-mark"></span>
                        </div>
                    </div>
                    <div v-else class="vc-unplayed">No Play Record</div>
                </div>
            </div>

            <footer class="mt-7">
                <span class="footer-text">MARISA BOT · SONG INFO</span>
            </footer>
    </MaiCardShell>
</template>

<script setup lang="ts">
import {computed, ref} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {context_get} from '@/GlobalVars'
import {dxScoreStar} from '@/components/maimai/utils/ordinal'
import {DIFF_NAMES, DIFF_COLORS, UTAGE, isUtageId, themeMainOf, bgKeyOf} from '@/components/maimai/utils/song_card'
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
const isUtage = computed(() => isUtageId(song.value?.Id ?? 0))

function buildDemoScore(): ScoreData {
    return {
        Song: {
            Id: 834,
            Title: 'PANDORA PARADOXXX',
            Type: 'SD',
            Artist: '削除',
            Genre: '舞萌',
            Bpm: 150,
            From: 'maimai FiNALE',
            IsNew: true,
        },
        Player: {Nickname: 'Marisa ★'},
        Charts: [
            {LevelIndex: 0, Level: '7',   Constant: 7.0,  Charter: '-',             MaxDx: 906,  Played: false, Achievement: null,     Rank: null,   Ra: null, Fc: null,  Fs: null,   DxScore: null},
            {LevelIndex: 1, Level: '11',  Constant: 11.4, Charter: '-',             MaxDx: 1560, Played: true,  Achievement: 100.8421, Rank: 'sssp', Ra: 256,  Fc: 'app', Fs: 'fdxp', DxScore: 1528},
            {LevelIndex: 2, Level: '13+', Constant: 13.8, Charter: 'PANDORA BOXXX', MaxDx: 2496, Played: true,  Achievement: 100.5123, Rank: 'sssp', Ra: 310,  Fc: 'ap',  Fs: 'fdx',  DxScore: 2398},
            {LevelIndex: 3, Level: '14+', Constant: 14.9, Charter: 'PANDORA BOXXX', MaxDx: 3255, Played: true,  Achievement: 100.1456, Rank: 'sss',  Ra: 322,  Fc: 'fcp', Fs: 'fsp',  DxScore: 3042},
            {LevelIndex: 4, Level: '15',  Constant: 15.0, Charter: 'PANDORA BOXXX', MaxDx: 3828, Played: true,  Achievement: 99.6234,  Rank: 'ssp',  Ra: 316,  Fc: 'fc',  Fs: 'fs',   DxScore: 3488},
        ],
    }
}

if (route.query.demo !== undefined) {
    data.value = buildDemoScore()
} else {
    axios.get(context_get, {params: {id: route.query.id, name: 'SongScore'}}).then(res => {
        data.value = typeof res.data === 'string' ? JSON.parse(res.data) : res.data
    })
}

function diffName(i: number) { return isUtage.value ? '宴' : DIFF_NAMES[Math.min(i, 4)] }
function diffColor(i: number) { return isUtage.value ? UTAGE.main : DIFF_COLORS[Math.min(i, 4)] }

const PIC = '/assets/maimai/pic'
function rankIcon(c: ChartScore) { return `${PIC}/rank_${c.Rank}.png` }
function fcIcon(c: ChartScore) { return `${PIC}/icon_${c.Fc}.png` }
function fsIcon(c: ChartScore) { return `${PIC}/icon_${c.Fs}.png` }
function starN(c: ChartScore) { return dxScoreStar(c.DxScore ?? 0, c.MaxDx) }
function starIcon(c: ChartScore) { return `${PIC}/music_icon_dxstar_${starN(c)}.png` }
function dxRate(c: ChartScore) { return c.MaxDx ? ((c.DxScore ?? 0) / c.MaxDx * 100).toFixed(1) : '0.0' }
function achInt(c: ChartScore) { return Math.floor(c.Achievement ?? 0) }
function achDec(c: ChartScore) { return (c.Achievement ?? 0).toFixed(4).split('.')[1] }

// FC/FS 标记与 rank 评级牌均已替换为游戏图集高分辨率版本（UI_MSS_MBase_Icon_* / UI_GAM_Rank_）并裁切到内容边界：
// 内容铺满画布、垂直居中、无截断，故各图标按同一 CSS 高度显示即视觉等高，无需再做 per-icon 归一化或垂直校正。
const MARK_BASE = 29, RANK_BASE = 32
function markStyle(_name: string | null) { return {height: MARK_BASE + 'px'} }
function rankStyle(_c: ChartScore) { return {height: RANK_BASE + 'px'} }

// 背景按最高难度上色（有 Re:MASTER 取白谱档、宴会场取宴），跟 mai song 一致
const topIdx = computed(() => Math.max(0, charts.value.length - 1))
const topKey = computed(() => bgKeyOf(topIdx.value, isUtage.value))
const themeMain = computed(() => themeMainOf(topIdx.value, isUtage.value))

function rowStyle(i: number) {
    const c = diffColor(i)
    return {
        border: '1px solid rgba(255,255,255,0.11)',
        '--rail-color': c,
        background: `linear-gradient(90deg, ${c}24 0%, rgba(0,0,0,0.34) 26%, rgba(0,0,0,0.34) 100%)`,
    }
}

</script>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>

<style scoped lang="postcss">
.section-tag { font-family: 'Microsoft YaHei',sans-serif; font-weight: bold; font-size: 21px; letter-spacing: 0.1em; border-radius: 9999px; padding: 4px 20px; background: #c64fe4; color: #fff; box-shadow: 0 0 0 2px rgba(255,255,255,0.8); white-space: nowrap; }

/* 子组件防糊底线：不修改共享子组件文件，仅在成绩卡内覆盖 <14px 淡灰标签 */
.mai-score :deep(.new-chip) { font-size: 14px; letter-spacing: 0.14em; padding: 3px 12px; }
.mai-score :deep(.player-label) { font-size: 14px; letter-spacing: 0.14em; color: rgba(255,255,255,0.75); }

/* shared row text */
.tabular-nums { font-variant-numeric: tabular-nums; }
.num { font-family: 'Torus',sans-serif; font-weight: bold; }

/* ───── 乐曲成绩表：左侧难度块 + 右侧单行平铺（列对齐 + 图标按内容高归一） ───── */
.vc-tbl { display: flex; flex-direction: column; gap: 9px; }
.vc-head { display: flex; align-items: flex-end; padding-bottom: 2px; }
.vc-head .vc-h-diff { width: 122px; flex-shrink: 0; }
.vc-h { font-family: 'Torus','Microsoft YaHei',sans-serif; font-weight: bold; font-size: 14px; letter-spacing: 0.04em; color: rgba(255,255,255,0.80); white-space: nowrap; }
.vc-h-c { text-align: center; }
.vc-row { --rail-width: 4px; --rail-top: 10px; --rail-bottom: 10px; display: flex; align-items: stretch; height: 54px; border-radius: 10px; overflow: hidden; }
.vc-chip { width: 122px; flex-shrink: 0; position: relative; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 1px; padding-left: 8px; background: rgba(8,8,16,0.34); }
.vc-chip::after { content: ''; position: absolute; right: 0; top: 10px; bottom: 10px; width: 1px; background: currentColor; opacity: .55; }
.vc-chip-name { font-family: 'SEGA NewRodin',sans-serif; font-weight: 900; font-size: 14px; line-height: 1.1; white-space: nowrap; }
.vc-chip-ds { font-family: 'Torus',sans-serif; font-weight: bold; font-size: 25px; line-height: 1; margin-top: 1px; }
.vc-cells { flex: 1; min-width: 0; display: grid; grid-template-columns: 110px 94px 32px 88px 54px 54px 76px; justify-content: space-between; align-items: center; padding-left: 16px; padding-right: 18px; }
/* 宴会场谱面无定数、Ra 无意义，去掉 Ra 列（表头与单元格均不渲染），列模板同步收成 6 列 */
.vc-cells--utg { grid-template-columns: 110px 94px 88px 54px 54px 76px; }
/* top: -2.5px = QingQiz 调节台手调值：几何居中后 Torus 大数字字形在 em 盒内偏下，上提回正 */
.vc-ach { display: flex; align-items: baseline; justify-content: flex-start; font-family: 'Torus',sans-serif; font-weight: bold; font-size: 19px; line-height: 1; position: relative; top: -2.5px; }
.vc-ach-int { font-weight: 900; font-size: 31px; }
.vc-ach-pct { font-size: 14px; opacity: 0.80; margin-left: 1px; }
.vc-cell { display: flex; align-items: center; }
.vc-cell-c { justify-content: center; }
.vc-cell-ra { font-family: 'Torus',sans-serif; font-weight: 800; font-size: 19px; }
.vc-cell-dx { font-family: 'Torus',sans-serif; font-weight: 800; font-size: 19px; color: rgba(255,255,255,0.95); }
.vc-cell-rate { font-family: 'Torus',sans-serif; font-weight: 800; font-size: 19px; color: rgba(255,255,255,0.85); }
/* FC / FS 两个标记各占一个等宽槽位、在槽内左对齐：带「+」的图标更宽时只向右延伸，圆章左缘逐行对齐 */
.vc-cell-mark { gap: 0; transform: translateX(5px); }
.vc-mslot { flex: 1 1 0; min-width: 0; display: flex; align-items: center; justify-content: flex-start; }
.vc-rank { display: block; }
.vc-star { height: 28px; display: block; }
.vc-mark { display: block; }
.vc-unplayed { flex: 1; display: flex; align-items: center; padding-left: 20px; font-family: 'SEGA NewRodin', sans-serif; font-weight: bold; font-size: 20px; color: rgba(255,255,255,0.65); letter-spacing: 0.22em; }
.footer-text { font-size: 14px; letter-spacing: 0.32em; color: rgba(255,255,255,0.74); }
</style>
