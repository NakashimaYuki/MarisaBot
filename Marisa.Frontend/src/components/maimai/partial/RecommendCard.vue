<template>
    <article class="recommend-row" :style="{'--diff-color': diffColor}">
        <div class="diff-bar"></div>
        <img :src="cover" @error="onCoverError" alt="" class="cover">

        <div class="content min-w-0">
            <div class="meta-row">
                <span class="diff-chip" :style="{color: diffColor, borderColor: diffColor}">
                    {{ diffName }} {{ item.Constant.toFixed(1) }}
                </span>
                <span class="type-chip" :class="item.Type === 'DX' ? 'type-dx' : 'type-sd'">{{ item.Type }}</span>
                <span class="action-chip" :class="{'plan-action-chip': showStep}">
                    <template v-if="showStep"><span class="step-label">STEP {{ stepNumber }}</span><span class="step-separator">·</span></template>
                    {{ actionLabel }}
                </span>
            </div>

            <div class="song-title mt-1.5">{{ item.Title }}</div>

            <div class="metrics mt-2">
                <div class="metric achievement-metric">
                    <span class="metric-label">达成率</span>
                    <template v-if="item.CurrentAchievement != null">
                        <span class="metric-old">{{ item.CurrentAchievement.toFixed(4) }}%</span>
                        <span class="arrow">→</span>
                    </template>
                    <span class="metric-main">{{ item.TargetAchievement.toFixed(4) }}%</span>
                </div>
                <div class="metric rating-metric">
                    <span class="metric-label">单曲 Rating</span>
                    <span class="metric-old">{{ item.BaselineRating }}</span>
                    <span class="arrow">→</span>
                    <span class="metric-main">{{ item.TargetRating }}</span>
                    <span class="gain">+{{ item.Gain }}</span>
                </div>
            </div>

            <div class="subline mt-2.5">
                <span v-if="item.Difficulty" class="fit-info">
                    {{ difficultyText }}
                    <template v-if="item.Difficulty.Rank != null"> · 同定数 #{{ item.Difficulty.Rank }}/{{ item.Difficulty.Of }}</template>
                </span>
                <span v-else class="fit-info muted">暂无拟合难度数据</span>
                <span v-if="item.Replaced" class="replacement">
                    替换地板：{{ item.Replaced.Title }} · Ra {{ item.Replaced.Rating }}
                </span>
            </div>
        </div>
    </article>
</template>

<script setup lang="ts">
import {computed, ref, watchEffect} from 'vue'
import type {RecommendationItem} from '@/components/maimai/utils/recommend_t'
import {COVER_FALLBACK, DIFF_COLORS, DIFF_NAMES, coverSrcOf} from '@/components/maimai/utils/song_card'

const props = defineProps<{item: RecommendationItem; showStep: boolean}>()

const cover = ref('')
watchEffect(() => { cover.value = coverSrcOf(props.item.SongId) })
function onCoverError() { cover.value = COVER_FALLBACK }

const diffColor = computed(() => DIFF_COLORS[Math.min(props.item.LevelIndex, 4)] ?? '#999')
const diffName = computed(() => DIFF_NAMES[Math.min(props.item.LevelIndex, 4)] ?? props.item.Level)
const stepNumber = computed(() => props.item.Step.toString().padStart(2, '0'))
const actionLabel = computed(() => props.item.Action === 'upgrade' ? '提升成绩' : `进入 ${props.item.Bucket === 'old' ? 'B35' : 'B15'}`)
const difficultyText = computed(() => {
    const d = props.item.Difficulty!
    if (d.Kind === 'fitted_ds') {
        return d.Personalized
            ? `当前 Rating 拟合定数 ${d.Value.toFixed(2)}`
            : `综合拟合定数 ${d.Value.toFixed(2)}`
    }
    return d.Personalized
        ? `当前 Rating 难度百分位 ${d.Value.toFixed(1)}%`
        : `同等级难度百分位 ${d.Value.toFixed(1)}%`
})
</script>

<style scoped lang="postcss">
.recommend-row { position: relative; display: flex; align-items: center; gap: 18px; min-height: 142px; padding: 15px 20px 15px 24px; border-radius: 16px; overflow: hidden; background: rgba(5,7,18,0.52); border: 1px solid rgba(255,255,255,0.14); box-shadow: inset 0 1px 0 rgba(255,255,255,0.06), 0 8px 20px -12px rgba(0,0,0,0.65); }
.diff-bar { position: absolute; inset: 12px auto 12px 7px; width: 5px; border-radius: 9999px; background: var(--diff-color); box-shadow: 0 0 12px color-mix(in srgb, var(--diff-color) 55%, transparent); }
.cover { flex: 0 0 100px; width: 100px; height: 100px; object-fit: cover; border-radius: 12px; box-shadow: 0 0 0 3px rgba(255,255,255,0.82), 0 8px 18px -6px rgba(0,0,0,0.8); }
.content { flex: 1 1 auto; }
.meta-row { display: flex; align-items: center; gap: 8px; min-width: 0; }
.song-title { min-width: 0; font-family: 'SEGA NewRodin','Microsoft YaHei',sans-serif; font-weight: 800; font-size: 22px; line-height: 1.25; color: #fff; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; text-shadow: 0 2px 4px rgba(0,0,0,0.5); }
.type-chip, .diff-chip, .action-chip { flex: 0 0 auto; white-space: nowrap; border-radius: 9999px; line-height: 1.25; }
.diff-chip { font-family: 'SEGA NewRodin',sans-serif; font-weight: 900; font-size: 14px; border: 1px solid; padding: 2px 11px; background: rgba(0,0,0,0.34); }
.type-chip { font-family: 'Torus',sans-serif; font-weight: 900; font-size: 14px; border: 1px solid; padding: 2px 9px; }
.type-dx { color: #ffca64; border-color: rgba(255,189,71,0.55); background: rgba(255,155,40,0.16); }
.type-sd { color: #dce4f2; border-color: rgba(220,228,242,0.38); background: rgba(255,255,255,0.08); }
.action-chip { margin-left: auto; font-family: 'Microsoft YaHei',sans-serif; font-weight: 700; font-size: 14px; color: rgba(255,255,255,0.92); background: rgba(255,255,255,0.11); border: 1px solid rgba(255,255,255,0.16); padding: 2px 12px; }
.plan-action-chip { background: rgba(255,255,255,0.09); border-color: rgba(255,255,255,0.2); }
.step-label { font-family: 'Torus',sans-serif; font-weight: 900; color: var(--diff-color); }
.step-separator { margin: 0 5px; color: rgba(255,255,255,0.45); }
.metrics { display: flex; align-items: baseline; justify-content: space-between; gap: 16px; }
.metric { display: flex; align-items: baseline; gap: 6px; min-width: 0; font-family: 'Torus','Microsoft YaHei',sans-serif; font-variant-numeric: tabular-nums; white-space: nowrap; }
.achievement-metric { flex: 1 1 auto; }
.rating-metric { flex: 0 0 auto; }
.metric-label { font-family: 'Microsoft YaHei',sans-serif; font-weight: 700; font-size: 15px; color: rgba(255,255,255,0.68); margin-right: 2px; }
.metric-old { font-weight: 700; font-size: 16px; color: rgba(255,255,255,0.74); }
.metric-main { font-weight: 900; font-size: 23px; line-height: 1.05; color: #fff; }
.arrow { font-size: 15px; color: rgba(255,255,255,0.52); }
.gain { margin-left: 4px; padding: 2px 10px; border-radius: 9999px; font-weight: 900; font-size: 22px; line-height: 1.05; color: #72f7b8; background: rgba(101,239,173,0.15); border: 1px solid rgba(101,239,173,0.38); }
.subline { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; column-gap: 14px; row-gap: 4px; min-width: 0; padding-top: 8px; border-top: 1px solid rgba(255,255,255,0.09); }
.fit-info, .replacement { max-width: 100%; font-family: 'Torus','Microsoft YaHei',sans-serif; font-weight: 700; font-size: 15px; line-height: 1.3; color: rgba(255,255,255,0.78); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.replacement { color: rgba(255,255,255,0.68); }
.muted { color: rgba(255,255,255,0.56); }
</style>
