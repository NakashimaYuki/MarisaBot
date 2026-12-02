<template>
    <div class="mai-dxplate" :class="{ 'is-empty': rating == null }" :style="{ width: `${width}px` }">
        <img :src="`/assets/maimai/dxrating/${tier}.png`" alt="" class="mai-dxplate-bg"/>
        <div v-if="rating != null" class="mai-dxplate-nums">
            <div v-for="(digit, i) in digits" :key="i" class="mai-dxplate-cell">
                <img v-if="digit !== null" :src="`/assets/maimai/dxrating/num/${digit}.png`" :alt="digit"/>
            </div>
        </div>
        <div v-else class="mai-dxplate-empty-label">—</div>
    </div>
</template>

<script setup lang="ts">
import {computed} from 'vue'

const props = withDefaults(defineProps<{
    rating: number | null | undefined
    width?: number
}>(), {
    width: 244,
})

const TIER_STEPS = [1000, 2000, 4000, 7000, 10000, 12000, 13000, 14000, 14500, 15000]

const tier = computed(() => {
    const ra = props.rating ?? 0
    const idx = TIER_STEPS.filter(step => ra >= step).length + 1
    return String(idx).padStart(2, '0')
})

const digits = computed<(string | null)[]>(() => {
    if (props.rating == null) return [null, null, null, null, null]
    const str = String(Math.max(0, Math.min(99999, Math.round(props.rating))))
    const padded: (string | null)[] = Array(Math.max(0, 5 - str.length)).fill(null)
    for (const ch of str.slice(-5)) padded.push(ch)
    return padded
})
</script>

<style scoped>
.mai-dxplate {
    position: relative;
    aspect-ratio: 664 / 130;
    flex-shrink: 0;
    filter: drop-shadow(0 6px 12px rgba(20, 25, 43, 0.16));
}

.mai-dxplate.is-empty {
    opacity: 0.45;
    filter: grayscale(0.5);
}

.mai-dxplate-bg {
    width: 100%;
    height: 100%;
    display: block;
    object-fit: contain;
}

.mai-dxplate-nums {
    position: absolute;
    left: 46.4%;
    top: 16.9%;
    width: 40.4%;
    height: 65.4%;
    transform: translateY(7.81%);
    display: flex;
    align-items: center;
}

.mai-dxplate-cell {
    flex: 1 1 0;
    height: 100%;
    display: flex;
    align-items: center;
    justify-content: center;
}

.mai-dxplate-cell + .mai-dxplate-cell {
    margin-left: -3.03%;
}

.mai-dxplate-cell img {
    height: 62.35%;
    width: auto;
    display: block;
}

.mai-dxplate-empty-label {
    position: absolute;
    left: 46.4%;
    top: 16.9%;
    width: 40.4%;
    height: 65.4%;
    display: flex;
    align-items: center;
    justify-content: center;
    font-family: 'Torus', sans-serif;
    font-size: 20px;
    font-weight: 700;
    color: #5a6480;
}
</style>
