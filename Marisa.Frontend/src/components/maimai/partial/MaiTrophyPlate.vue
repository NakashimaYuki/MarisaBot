<template>
    <span
        class="mai-trophy-plate"
        :class="[`is-${size}`, { 'is-block': block }]"
        :style="{ backgroundImage: `url(${trophyFramePath(color)})` }"
        :title="name"
    >{{ name }}</span>
</template>

<script setup lang="ts">
import {trophyFramePath} from '@/components/maimai/utils/year_summary_t'

withDefaults(defineProps<{
    name: string
    color?: string
    size?: 'sm' | 'md' | 'lg' | 'poster'
    block?: boolean
}>(), {
    color: 'Normal',
    size: 'md',
    block: false,
})
</script>

<style scoped>
.mai-trophy-plate {
    position: relative;
    z-index: 0;
    display: inline-block;
    box-sizing: border-box;
    min-width: 184px;
    max-width: 360px;
    height: 32px;
    line-height: 27px;
    padding: 0 22px;
    text-align: center;
    background-size: 100% 100%;
    background-repeat: no-repeat;
    font-family: 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
    font-weight: 700;
    font-size: 14px;
    color: #3b3b3b;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
    vertical-align: middle;
}

.mai-trophy-plate::before,
.mai-trophy-plate::after {
    content: '';
    position: absolute;
    z-index: -1;
    top: 0;
    bottom: 0;
    width: 24px;
    background-image: inherit;
    background-size: auto 100%;
    background-repeat: no-repeat;
}

.mai-trophy-plate::before {
    left: 0;
    background-position: left center;
}

.mai-trophy-plate::after {
    right: 0;
    background-position: right center;
}

.mai-trophy-plate.is-sm {
    height: 28px;
    line-height: 23px;
    padding: 0 18px;
    font-size: 13px;
    max-width: 300px;
}

.mai-trophy-plate.is-sm::before,
.mai-trophy-plate.is-sm::after {
    width: 22px;
}

.mai-trophy-plate.is-lg {
    height: 36px;
    line-height: 31px;
    padding: 0 24px;
    font-size: 16px;
    max-width: 400px;
}

.mai-trophy-plate.is-lg::before,
.mai-trophy-plate.is-lg::after {
    width: 26px;
}

.mai-trophy-plate.is-poster {
    height: 42px;
    line-height: 36px;
    padding: 0 30px;
    font-size: 20px;
    max-width: 440px;
}

.mai-trophy-plate.is-poster::before,
.mai-trophy-plate.is-poster::after {
    width: 32px;
}

.mai-trophy-plate.is-block {
    display: block;
    width: 100%;
    min-width: 0;
    max-width: none;
}
</style>
