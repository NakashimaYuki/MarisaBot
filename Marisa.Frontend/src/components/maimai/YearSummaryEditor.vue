<template>
    <div class="ys-studio" :class="{ 'has-mobile-dock': isMobileViewport && !isKeyboardOpen }">
        <!-- Slim, Purposeful Top Bar -->
        <header class="ys-topbar">
            <div class="ys-brand">
                <svg class="ys-brand-ring" viewBox="0 0 28 28" fill="none" aria-hidden="true">
                    <circle cx="14" cy="14" r="11" stroke="#111629" stroke-width="1.8" stroke-dasharray="6.5 2.15"/>
                    <circle cx="14" cy="14" r="4" fill="#1E5CE6"/>
                </svg>
                <span class="ys-brand-title is-full">舞萌DX 2026 版本总结</span>
                <span class="ys-brand-title is-short">DX2026 总结</span>
                <span
                    class="ys-sync-dot"
                    :class="syncDotClass"
                    :title="statusLine"
                    aria-hidden="true"
                ></span>
                <span class="ys-brand-status">{{ statusLine }}</span>
            </div>

            <div class="ys-topbar-actions">
                <!-- Mobile single escape-hatch / secondary action -->
                <template v-if="isMobileViewport">
                    <button
                        v-if="activeStep !== 'preview'"
                        type="button"
                        class="ys-btn-ghost ys-mobile-top-btn"
                        @click="goToStep('preview')"
                    >直接预览</button>
                    <button
                        v-else-if="hasSession"
                        type="button"
                        class="ys-btn-ghost ys-mobile-top-btn"
                        :disabled="saving"
                        @click="saveDraft"
                    >{{ saving ? '保存中…' : '仅存草稿' }}</button>
                </template>

                <!-- Desktop global quick actions -->
                <template v-else>
                    <button
                        v-if="hasSession"
                        type="button"
                        class="ys-btn-ghost"
                        :disabled="saving"
                        @click="saveDraft"
                    >{{ saving ? '保存中…' : '仅存草稿' }}</button>
                    <button
                        type="button"
                        class="ys-btn-primary"
                        :disabled="exporting"
                        @click="exportPng"
                    >{{ exportCtaText }}</button>
                </template>
            </div>
        </header>

        <!-- Mobile 5-Step Fixed Single-Row Progress Bar (Strict 2-char labels for 360px screens) -->
        <nav
            v-if="isMobileViewport"
            class="ys-mobile-stepper"
            role="tablist"
            aria-label="制作步骤"
        >
            <button
                v-for="step in mobileSteps"
                :key="step.key"
                type="button"
                role="tab"
                :aria-selected="activeStep === step.key"
                class="ys-step-pill"
                :class="{ 'is-on': activeStep === step.key, 'is-done': stepDone[step.key] }"
                @click="goToStep(step.key)"
            >
                <i class="ys-step-dot" aria-hidden="true"></i>
                <span class="ys-step-text">{{ step.shortLabel }}</span>
            </button>
        </nav>

        <!-- Local Draft Recovery Banner -->
        <div v-if="pendingLocalDraft" class="ys-notice is-info">
            <span>检测到本机上次未同步的编辑草稿，是否恢复？</span>
            <div style="display:flex;gap:8px;align-items:center;flex-shrink:0;">
                <button type="button" class="ys-notice-close" style="font-weight:700;" @click="restorePendingLocalDraft">恢复草稿</button>
                <button type="button" class="ys-notice-close" @click="dismissPendingLocalDraft">忽略</button>
            </div>
        </div>

        <!-- Global Notice Banner -->
        <div v-if="bannerNotice" class="ys-notice" :class="`is-${bannerNotice.tone}`">
            <span>{{ bannerNotice.text }}</span>
            <button type="button" class="ys-notice-close" @click="bannerNotice = null">关闭</button>
        </div>

        <main class="ys-workspace">
            <!-- Poster Preview Stage (PC: always visible on left; Mobile: Step 5 only) -->
            <section
                class="ys-stage"
                :class="{ 'is-hidden-mobile': activeStep !== 'preview' }"
                ref="stageRef"
            >
                <div class="ys-stage-banner">
                    <div class="ys-stage-hint">
                        <template v-if="isMobileViewport && hasSavedDraft">
                            已载入上次草稿 · 点击海报任意区域可直接微调，或点上方步骤自由跳步
                        </template>
                        <template v-else-if="isMobileViewport">
                            点击海报任意区域可直接回去微调，满意后点下方按钮生成高清图
                        </template>
                        <template v-else>
                            点击海报任意区域即可定位编辑对应板块
                        </template>
                    </div>
                    <div v-if="isMobileViewport && hasSession" class="ys-stage-subhint">
                        导出高清 PNG 时会自动同步草稿至 Bot，回群发「mai 版本总结」亦可直接出图
                    </div>
                </div>

                <div class="ys-stage-viewport" :style="stageWrapperStyle">
                    <div class="ys-stage-scaler" :style="stageScalerStyle" ref="posterBoxRef">
                        <year-summary-poster
                            v-if="showPosterPreview"
                            :draft="draft"
                            :all-plates="mergedPlates"
                            :interactive="true"
                            :active-section="posterActiveSection"
                            @select-section="selectSection"
                            @select-highlight-slot="selectHighlightSlot"
                        />
                    </div>
                </div>
            </section>

            <!-- Guided Inspector Panel (PC: 4-step right sidebar; Mobile: Steps 1-4) -->
            <aside
                class="ys-inspector"
                :class="{ 'is-hidden-mobile': activeStep === 'preview' }"
            >
                <!-- PC 4-Step Progress Tabs -->
                <nav class="ys-tabs" role="tablist" aria-label="编辑步骤">
                    <button
                        v-for="step in desktopSteps"
                        :key="step.key"
                        type="button"
                        role="tab"
                        :aria-selected="activeStep === step.key"
                        class="ys-tab"
                        :class="{ 'is-on': activeStep === step.key, 'is-done': stepDone[step.key] }"
                        @click="goToStep(step.key)"
                    >
                        <i class="ys-step-dot" aria-hidden="true"></i>
                        <span>{{ step.shortLabel }}</span>
                    </button>
                </nav>

                <div class="ys-panel-body" ref="panelBodyRef">
                    <!-- =========================================================
                         STEP 1: Profile & Timeline (profile + timeline merged)
                         ========================================================= -->
                    <div v-if="activeStep === 'profile'" class="ys-form-stack">
                        <div class="ys-step-intro">
                            <h2>第 1 步 · 确认档案与版本历程</h2>
                            <p v-if="isAutoSyncedProfile">
                                查分器档案已自动拉取，挑选一张喜欢的封面即可轻松进入下一步。
                            </p>
                            <p v-else-if="!hasSession">
                                输入落雪好友码或水鱼用户名即可一键载入资料，也可以直接手动填写。
                            </p>
                            <p v-else>
                                核对或补充你的玩家档案与本版本历程，未填项导出时会自动隐藏。
                            </p>
                        </div>

                        <!-- Guest Quick Lookup (top priority when no session) -->
                        <div v-if="!hasSession" class="ys-field-group ys-guest-card">
                            <div class="ys-group-title">一键载入查分器资料</div>
                            <div class="ys-segmented">
                                <button
                                    type="button"
                                    :class="{ 'is-on': guestSource === 'lxns' }"
                                    @click="guestSource = 'lxns'"
                                >落雪好友码（推荐）</button>
                                <button
                                    type="button"
                                    :class="{ 'is-on': guestSource === 'divingfish' }"
                                    @click="guestSource = 'divingfish'"
                                >水鱼用户名</button>
                            </div>
                            <div class="ys-inline-row">
                                <input
                                    v-model="guestQuery"
                                    type="text"
                                    class="ys-input"
                                    :placeholder="guestSource === 'lxns' ? '输入落雪好友码（纯数字）' : '输入水鱼用户名'"
                                    @keyup.enter="runGuestLookup"
                                />
                                <button
                                    type="button"
                                    :class="isGuestCompletelyEmpty ? 'ys-btn-accent' : 'ys-btn-subtle'"
                                    :disabled="lookingUp"
                                    @click="runGuestLookup"
                                >{{ lookingUp ? '查询中…' : '载入' }}</button>
                            </div>
                        </div>

                        <!-- Auto-Synced Summary Card (reassurance for lxns / divingfish) -->
                        <div v-if="hasProfileSummary" class="ys-sync-card">
                            <div class="ys-sync-card-top">
                                <div class="ys-sync-avatar">
                                    <fallback-image
                                        v-if="profileIconSources.length"
                                        :key="`sync-ic-${draft.player.iconId}`"
                                        :src="profileIconSources"
                                        fallback=""
                                        alt=""
                                    />
                                    <span v-else class="ys-sync-monogram">{{ profileMonogram }}</span>
                                </div>
                                <div class="ys-sync-meta">
                                    <div class="ys-sync-name-row">
                                        <strong>{{ draft.player.nickname || '未填昵称' }}</strong>
                                        <span class="ys-sync-badge" :class="draft.player.source === 'lxns' ? 'is-ok' : 'is-info'">
                                            {{ draft.player.source === 'lxns' ? '落雪已自动同步 ✓' : draft.player.source === 'divingfish' ? '水鱼已载入 ✓' : '已填写 ✓' }}
                                        </span>
                                    </div>
                                    <div class="ys-sync-stats">
                                        <span v-if="displayEndRating">Rating <b>{{ displayEndRating }}</b></span>
                                        <span v-if="ratingRangeSummary">{{ ratingRangeSummary }}</span>
                                        <span v-if="(draft.timeline.trendPoints?.length ?? 0) >= 2" class="ys-sync-curve-tag">走势曲线 ✓</span>
                                    </div>
                                </div>
                            </div>
                            <div v-if="draft.player.source !== 'lxns'" class="ys-sync-tip">
                                绑定落雪查分器可额外自动拉取头像、姓名框、称号、段位与 DX2026 Rating 曲线；当前也可在下方折叠区手动补充。
                            </div>
                        </div>

                        <!-- Lightweight Action 1: Hero Cover Preset -->
                        <div class="ys-field-group">
                            <div class="ys-group-title">首屏主视觉封面</div>
                            <div class="ys-hero-grid">
                                <button
                                    v-for="preset in availableHeroPresets"
                                    :key="preset.frameId"
                                    type="button"
                                    class="ys-hero-option"
                                    :class="{ 'is-on': draft.heroFrameId === preset.frameId }"
                                    @click="draft.heroFrameId = preset.frameId"
                                >
                                    <div class="ys-hero-thumb">
                                        <fallback-image
                                            :key="`hero-${preset.frameId}`"
                                            :src="lxnsAssetSources('frame', preset.frameId)"
                                            fallback="/assets/maimai/pic/mai_splash.png"
                                            alt=""
                                        />
                                    </div>
                                    <span>{{ preset.label }}</span>
                                </button>
                            </div>
                        </div>

                        <!-- Lightweight Action 2: Play Count (optional with de-stress hint) -->
                        <div class="ys-field-group" ref="playCountGroupRef">
                            <div class="ys-group-head-row">
                                <div class="ys-group-title">本版本游玩次数</div>
                                <span class="ys-opt-pill">选填</span>
                            </div>
                            <label class="ys-field">
                                <input
                                    :value="draft.timeline.playCount ?? ''"
                                    type="number"
                                    inputmode="numeric"
                                    min="0"
                                    max="99999"
                                    class="ys-input"
                                    placeholder="例如 808（自动按 6 个月折算月均）"
                                    @input="onNullableInt($event, v => draft.timeline.playCount = v)"
                                />
                            </label>
                            <div v-if="draft.timeline.playCount != null" class="ys-computed-line">
                                月均游玩：<b>{{ (draft.timeline.playCount / 6).toFixed(1) }}</b> 次 / 月
                            </div>
                            <div class="ys-destress-hint">
                                记不清可留空，导出时自动隐藏不留白
                            </div>
                        </div>

                        <!-- Collapsible Detailed Profile & Rating Drawer -->
                        <div class="ys-accordion" :class="{ 'is-open': profileDetailsOpen }">
                            <button
                                type="button"
                                class="ys-accordion-head"
                                :aria-expanded="profileDetailsOpen"
                                @click="profileDetailsOpen = !profileDetailsOpen"
                            >
                                <div class="ys-accordion-title-wrap">
                                    <span class="ys-accordion-title">微调昵称 / 称号 / 段位 / Rating 轨迹</span>
                                    <span class="ys-accordion-badge" :class="{ 'is-filled': hasProfileSummary }">
                                        {{ hasProfileSummary ? '已填 ✓' : '可补充' }}
                                    </span>
                                </div>
                                <span class="ys-chevron" aria-hidden="true">▾</span>
                            </button>

                            <div v-if="profileDetailsOpen" class="ys-accordion-body">
                                <div class="ys-readonly-bar">
                                    <span>版本周期：2026-06-11 至 2026-12-11</span>
                                    <span>共 6 个月</span>
                                </div>

                                <label class="ys-field">
                                    <span>玩家昵称</span>
                                    <input v-model="draft.player.nickname" type="text" maxlength="32" class="ys-input" placeholder="输入游戏昵称"/>
                                </label>

                                <div class="ys-two-col">
                                    <label class="ys-field">
                                        <span>当前 Rating</span>
                                        <input v-model.number="draft.player.currentRating" type="number" inputmode="numeric" min="0" max="25000" class="ys-input"/>
                                    </label>
                                    <label class="ys-field">
                                        <span>段位</span>
                                        <select v-model="draft.player.courseRank" class="ys-input">
                                            <option :value="null">不显示</option>
                                            <option v-for="d in danOptions" :key="d.value" :value="d.value">{{ d.label }}</option>
                                        </select>
                                    </label>
                                </div>

                                <div class="ys-two-col">
                                    <label class="ys-field">
                                        <span>称号文字</span>
                                        <input v-model="draft.player.trophyName" type="text" maxlength="80" class="ys-input" placeholder="如 Set sail for the Heaven"/>
                                    </label>
                                    <label class="ys-field">
                                        <span>称号框色</span>
                                        <select v-model="draft.player.trophyColor" class="ys-input">
                                            <option value="Normal">普通</option>
                                            <option value="Bronze">铜框</option>
                                            <option value="Silver">银框</option>
                                            <option value="Gold">金框</option>
                                            <option value="Rainbow">虹框</option>
                                        </select>
                                    </label>
                                </div>

                                <div class="ys-subdivider">DX Rating 变化（选填）</div>

                                <div class="ys-two-col">
                                    <label class="ys-field">
                                        <span>版本初 Rating</span>
                                        <input
                                            :value="draft.timeline.startRating ?? ''"
                                            type="number"
                                            inputmode="numeric"
                                            min="0"
                                            max="25000"
                                            class="ys-input"
                                            placeholder="如 16234"
                                            @input="onNullableInt($event, v => draft.timeline.startRating = v)"
                                        />
                                    </label>
                                    <label class="ys-field">
                                        <span>版本初日期</span>
                                        <input v-model="draft.timeline.startRatingDate" type="text" maxlength="20" class="ys-input" placeholder="如 2026-06-16"/>
                                    </label>
                                </div>

                                <div class="ys-two-col">
                                    <label class="ys-field">
                                        <span>版本末 Rating</span>
                                        <input
                                            :value="draft.timeline.endRating ?? ''"
                                            type="number"
                                            inputmode="numeric"
                                            min="0"
                                            max="25000"
                                            class="ys-input"
                                            placeholder="如 16367"
                                            @input="onNullableInt($event, v => draft.timeline.endRating = v)"
                                        />
                                    </label>
                                    <label class="ys-field">
                                        <span>版本末日期</span>
                                        <input v-model="draft.timeline.endRatingDate" type="text" maxlength="20" class="ys-input" placeholder="如 2026-11-27"/>
                                    </label>
                                </div>
                            </div>
                        </div>
                    </div>

                    <!-- =========================================================
                         STEP 2: Highlight Songs
                         ========================================================= -->
                    <div v-else-if="activeStep === 'highlights'" class="ys-form-stack">
                        <div class="ys-step-intro">
                            <h2>第 2 步 · 挑选含金量代表曲</h2>
                            <p>挑 1–4 首本版本最难忘的乐曲（不选导出时自动隐藏）。</p>
                        </div>

                        <!-- P0 Quick-Fill Top 4 by RA -->
                        <div v-if="playerScores.length > 0" class="ys-quickfill-card">
                            <div class="ys-quickfill-text">
                                <strong>想省事 1 秒成片？</strong>
                                <span>自动按个人单曲 RA 填入前 {{ Math.min(4, playerScores.length) }} 首，随时可改短评或换曲</span>
                            </div>
                            <button
                                type="button"
                                class="ys-btn-accent ys-quickfill-btn"
                                @click="fillTop4Highlights"
                            >一键填入高 RA 前 4 首</button>
                        </div>

                        <!-- Slot selector -->
                        <div class="ys-slot-wrap">
                            <div class="ys-segmented">
                                <button
                                    v-for="idx in [0, 1, 2, 3]"
                                    :key="idx"
                                    type="button"
                                    :class="{ 'is-on': activeHighlightIdx === idx }"
                                    @click="activeHighlightIdx = idx"
                                >第 {{ idx + 1 }} 首{{ draft.highlightSongs[idx] ? ' ✓' : '' }}</button>
                            </div>
                            <div v-if="selectedHighlightCount === 3" class="ys-destress-hint">
                                已选 3 首：导出时第 1 首将自动升格为通栏主代表曲
                            </div>
                        </div>

                        <!-- Inline Pick Feedback Toast -->
                        <div v-if="pickToast" class="ys-inline-toast" role="status">
                            {{ pickToast }}
                        </div>

                        <!-- Current Selected Slot Editor (Compact: Tag + PC visible, 5 numeric fields collapsible) -->
                        <div v-if="currentHighlightSong" class="ys-field-group ys-selected-card">
                            <div class="ys-selected-song-head">
                                <div class="ys-selected-song-meta">
                                    <div class="ys-selected-song-name">
                                        第 {{ activeHighlightIdx + 1 }} 首 · {{ currentHighlightSong.title }}
                                    </div>
                                    <div class="ys-selected-song-sub">
                                        {{ diffZh(currentHighlightSong.levelIndex) }} {{ currentHighlightSong.constant.toFixed(1) }}
                                        · {{ currentHighlightSong.achievement.toFixed(4) }}%
                                        · RA {{ currentHighlightSong.rating }}
                                    </div>
                                </div>
                                <button type="button" class="ys-link-danger" @click="clearHighlightSlot(activeHighlightIdx)">清空</button>
                            </div>

                            <label class="ys-field">
                                <span>专属短评 / 标签（选填，最多 24 字）</span>
                                <input
                                    v-model="currentHighlightSong.tag"
                                    type="text"
                                    maxlength="24"
                                    class="ys-input"
                                    placeholder="如：本版本最满意的鸟加 / 神曲神谱"
                                />
                            </label>

                            <label class="ys-field">
                                <span>单曲 PC（选填，留空不显示）</span>
                                <input
                                    :value="currentHighlightSong.playCount ?? ''"
                                    type="number"
                                    inputmode="numeric"
                                    min="1"
                                    max="9999"
                                    class="ys-input"
                                    placeholder="例如 61"
                                    @input="onNullableInt($event, v => { if (currentHighlightSong) currentHighlightSong.playCount = v })"
                                />
                            </label>

                            <!-- Collapsible 5 numeric score fields -->
                            <div class="ys-accordion is-compact" :class="{ 'is-open': highlightScoreDetailsOpen }">
                                <button
                                    type="button"
                                    class="ys-accordion-head"
                                    :aria-expanded="highlightScoreDetailsOpen"
                                    @click="highlightScoreDetailsOpen = !highlightScoreDetailsOpen"
                                >
                                    <div class="ys-accordion-title-wrap">
                                        <span class="ys-accordion-title">微调成绩数值（达成率 / 定数 / DX分 / FC / FS）</span>
                                    </div>
                                    <span class="ys-chevron" aria-hidden="true">▾</span>
                                </button>

                                <div v-if="highlightScoreDetailsOpen" class="ys-accordion-body">
                                    <div class="ys-two-col">
                                        <label class="ys-field">
                                            <span>达成率 (%)</span>
                                            <input
                                                v-model.number="currentHighlightSong.achievement"
                                                type="number"
                                                step="0.0001"
                                                min="0"
                                                max="101"
                                                class="ys-input"
                                                @change="recalcHighlight(activeHighlightIdx)"
                                            />
                                        </label>
                                        <label class="ys-field">
                                            <span>定数</span>
                                            <input
                                                v-model.number="currentHighlightSong.constant"
                                                type="number"
                                                step="0.1"
                                                min="1"
                                                max="15.5"
                                                class="ys-input"
                                                @change="recalcHighlight(activeHighlightIdx)"
                                            />
                                        </label>
                                    </div>

                                    <div class="ys-two-col">
                                        <label class="ys-field">
                                            <span>FC 标记</span>
                                            <select v-model="currentHighlightSong.fc" class="ys-input">
                                                <option value="">无</option>
                                                <option value="fc">FC</option>
                                                <option value="fcp">FC+</option>
                                                <option value="ap">AP</option>
                                                <option value="app">AP+</option>
                                            </select>
                                        </label>
                                        <label class="ys-field">
                                            <span>FS 标记</span>
                                            <select v-model="currentHighlightSong.fs" class="ys-input">
                                                <option value="">无</option>
                                                <option value="sync">SYNC</option>
                                                <option value="fs">FS</option>
                                                <option value="fsp">FS+</option>
                                                <option value="fsd">FDX</option>
                                                <option value="fsdp">FDX+</option>
                                            </select>
                                        </label>
                                    </div>

                                    <label class="ys-field">
                                        <span>DX 分数</span>
                                        <input v-model.number="currentHighlightSong.dxScore" type="number" inputmode="numeric" min="0" class="ys-input"/>
                                    </label>
                                </div>
                            </div>
                        </div>

                        <!-- Song Search & Picker -->
                        <div class="ys-field-group">
                            <div class="ys-group-title">搜索并填入第 {{ activeHighlightIdx + 1 }} 首</div>
                            <div class="ys-segmented">
                                <button
                                    type="button"
                                    :class="{ 'is-on': songPickerSource === 'scores' }"
                                    @click="songPickerSource = 'scores'"
                                >我的成绩（{{ playerScores.length }}）</button>
                                <button
                                    type="button"
                                    :class="{ 'is-on': songPickerSource === 'all' }"
                                    @click="songPickerSource = 'all'"
                                >全部曲库</button>
                            </div>

                            <input
                                v-model="highlightSearch"
                                type="text"
                                class="ys-input"
                                placeholder="搜索曲名或歌曲 ID…"
                            />

                            <div v-if="songPickerSource === 'scores'" class="ys-picker-list">
                                <button
                                    v-for="item in filteredPlayerScores"
                                    :key="`${item.songId}-${item.levelIndex}`"
                                    type="button"
                                    class="ys-picker-song"
                                    :class="{ 'is-picked-in-slots': isScoreInHighlights(item.songId, item.levelIndex) }"
                                    @click="pickScoreForHighlight(item)"
                                >
                                    <div class="ys-picker-thumb">
                                        <fallback-image
                                            :key="`sc-${item.songId}-${item.levelIndex}`"
                                            :src="maimai_alternativeCover(item.songId)"
                                            fallback="/assets/maimai/cover/0.png"
                                            loading="lazy"
                                            decoding="async"
                                            alt=""
                                        />
                                    </div>
                                    <div class="ys-picker-meta">
                                        <div class="ys-picker-title">{{ item.title }}</div>
                                        <div class="ys-picker-sub">
                                            {{ diffZh(item.levelIndex) }} {{ item.constant.toFixed(1) }} · {{ item.achievement.toFixed(4) }}% · RA {{ item.rating }}
                                        </div>
                                    </div>
                                    <span v-if="isScoreInHighlights(item.songId, item.levelIndex)" class="ys-picked-pill">已选</span>
                                </button>
                                <button
                                    v-if="filteredPlayerScores.length < matchedPlayerScores.length"
                                    type="button"
                                    class="ys-load-more"
                                    @click="songPickerLimit += 40"
                                >加载更多（已显示 {{ filteredPlayerScores.length }} / {{ matchedPlayerScores.length }}）</button>
                                <div v-if="filteredPlayerScores.length === 0" class="ys-empty-hint">
                                    {{ playerScores.length === 0 ? '未载入个人成绩，可切换到「全部曲库」挑选。' : '未找到匹配成绩' }}
                                </div>
                            </div>

                            <div v-else class="ys-picker-list">
                                <div v-for="song in filteredCnSongs" :key="song.id" class="ys-picker-cn-song">
                                    <div class="ys-picker-cn-head">
                                        <div class="ys-picker-thumb">
                                            <fallback-image
                                                :key="`cn-${song.id}`"
                                                :src="maimai_alternativeCover(song.id)"
                                                fallback="/assets/maimai/cover/0.png"
                                                loading="lazy"
                                                decoding="async"
                                                alt=""
                                            />
                                        </div>
                                        <div class="ys-picker-meta">
                                            <div class="ys-picker-title">{{ song.title }}</div>
                                            <div class="ys-picker-sub">#{{ song.id }} · {{ song.type }}</div>
                                        </div>
                                    </div>
                                    <div class="ys-diff-pills">
                                        <button
                                            v-for="(lv, lvIdx) in song.levels"
                                            :key="lvIdx"
                                            type="button"
                                            class="ys-diff-pick"
                                            :style="{ '--dc': DIFF_COLORS[lvIdx] }"
                                            @click="pickCnSongForHighlight(song, lvIdx)"
                                        >{{ diffZh(lvIdx) }} {{ lv }}</button>
                                    </div>
                                </div>
                                <button
                                    v-if="filteredCnSongs.length < matchedCnSongs.length"
                                    type="button"
                                    class="ys-load-more"
                                    @click="songPickerLimit += 30"
                                >加载更多（已显示 {{ filteredCnSongs.length }} / {{ matchedCnSongs.length }}）</button>
                                <div v-if="filteredCnSongs.length === 0" class="ys-empty-hint">输入曲名或 ID 搜索曲库</div>
                            </div>
                        </div>
                    </div>

                    <!-- =========================================================
                         STEP 3: 2026 Achieved Plates
                         ========================================================= -->
                    <div v-else-if="activeStep === 'plates'" class="ys-form-stack">
                        <div class="ys-step-intro">
                            <h2>第 3 步 · 2026 新取得牌子</h2>
                            <p>今年新拿到牌子了吗？（不选导出时自动隐藏此板块）</p>
                        </div>

                        <div class="ys-field-group">
                            <div class="ys-group-title">已选 2026 新取得牌子（{{ draft.achievedPlates.length }}/20）</div>
                            <button
                                type="button"
                                class="ys-none-plate-btn"
                                :class="{ 'is-on': draft.achievedPlates.length === 0 }"
                                @click="clearAchievedPlates"
                            >
                                <div class="ys-none-plate-main">
                                    <strong>无（本版本未取得牌子）</strong>
                                    <span>导出总结图时将自动隐藏「2026 取得牌子」板块</span>
                                </div>
                                <em class="ys-none-plate-badge">{{ draft.achievedPlates.length === 0 ? '已选' : '点此清空' }}</em>
                            </button>
                            <div v-if="draft.achievedPlates.length > 0" class="ys-selected-chips">
                                <div v-for="(key, idx) in draft.achievedPlates" :key="key" class="ys-order-chip">
                                    <span>{{ key }}</span>
                                    <button type="button" :disabled="idx === 0" @click="moveItem(draft.achievedPlates, idx, -1)">‹</button>
                                    <button type="button" :disabled="idx === draft.achievedPlates.length - 1" @click="moveItem(draft.achievedPlates, idx, 1)">›</button>
                                    <button type="button" class="is-remove" @click="toggleAchievedPlate(key)">×</button>
                                </div>
                            </div>
                            <div v-else class="ys-empty-hint">若你在 DX2026 新取得了牌子，可在下方直接勾选（查分器已检测达成的会置顶标出）。</div>
                        </div>

                        <div class="ys-field-group">
                            <div class="ys-inline-row">
                                <input v-model="plateSearch" type="text" class="ys-input" placeholder="筛选牌子名（如 彩极 / 祝将）"/>
                                <select v-model="plateTierFilter" class="ys-input ys-select-narrow">
                                    <option value="all">全部</option>
                                    <option value="unlocked">仅已达成</option>
                                    <option value="舞舞">舞舞</option>
                                    <option value="神">神</option>
                                    <option value="将">将</option>
                                    <option value="极">极</option>
                                    <option value="霸者">霸者</option>
                                </select>
                            </div>

                            <div class="ys-grid-scroll is-plates">
                                <div class="ys-plate-picker-grid">
                                    <button
                                        v-for="p in filteredAchievedPlateOptions"
                                        :key="p.key"
                                        type="button"
                                        class="ys-plate-pick"
                                        :class="{ 'is-on': draft.achievedPlates.includes(p.key), 'is-unlocked': p.unlocked }"
                                        @click="toggleAchievedPlate(p.key)"
                                    >
                                        <div class="ys-plate-pick-img">
                                            <img :src="p.image" :alt="p.key" loading="lazy"/>
                                        </div>
                                        <div class="ys-plate-pick-meta">
                                            <span>{{ p.key }}</span>
                                            <small v-if="p.unlocked">已达成</small>
                                        </div>
                                    </button>
                                </div>
                            </div>
                        </div>
                    </div>

                    <!-- =========================================================
                         STEP 4: Next Version Wishlist (2 Open + 4 Collapsible Cards)
                         ========================================================= -->
                    <div v-else-if="activeStep === 'wishlist'" class="ys-form-stack">
                        <div class="ys-step-intro">
                            <h2>第 4 步 · 下版本展望与寄语</h2>
                            <p>面向舞萌DX 2027 · CiRCLE，全部选填，未填项目导出时自动隐藏不留白。</p>
                        </div>

                        <!-- Always-Expanded Hero 1 & 2: Message + Target Rating -->
                        <div class="ys-field-group">
                            <div class="ys-group-head-row">
                                <div class="ys-group-title">下版本寄语（手写体展示）</div>
                                <span class="ys-char-count">{{ (draft.wishlist.message || '').length }}/300</span>
                            </div>
                            <textarea
                                v-model="draft.wishlist.message"
                                rows="3"
                                maxlength="300"
                                class="ys-input ys-textarea"
                                placeholder="写一句给下版本自己和群友的话（留空不显示）…"
                            ></textarea>

                            <div class="ys-target-ra-wrap">
                                <div class="ys-group-head-row">
                                    <div class="ys-group-title">下版本目标 Rating</div>
                                    <span v-if="targetRatingDeltaText" class="ys-delta-chip">{{ targetRatingDeltaText }}</span>
                                    <span v-else class="ys-opt-pill">选填</span>
                                </div>
                                <input
                                    :value="draft.wishlist.targetRating ?? ''"
                                    type="number"
                                    inputmode="numeric"
                                    min="0"
                                    max="25000"
                                    class="ys-input"
                                    placeholder="例如 16450"
                                    @input="onNullableInt($event, v => draft.wishlist.targetRating = v)"
                                />
                            </div>
                        </div>

                        <!-- Accordion 1: Wishlist Songs -->
                        <div class="ys-accordion" :class="{ 'is-open': wishOpen.songs }">
                            <button
                                type="button"
                                class="ys-accordion-head"
                                :aria-expanded="wishOpen.songs"
                                @click="wishOpen.songs = !wishOpen.songs"
                            >
                                <div class="ys-accordion-title-wrap">
                                    <span class="ys-accordion-title">想玩的 CiRCLE 乐曲</span>
                                    <span class="ys-accordion-badge" :class="{ 'is-filled': draft.wishlist.songs.length > 0 }">
                                        {{ draft.wishlist.songs.length > 0 ? `已选 ${draft.wishlist.songs.length}/3 ✓` : '0/3 · 选填' }}
                                    </span>
                                </div>
                                <span class="ys-chevron" aria-hidden="true">▾</span>
                            </button>

                            <div v-if="wishOpen.songs" class="ys-accordion-body">
                                <div class="ys-group-head-row">
                                    <span class="ys-destress-hint">最多挑选 3 首新版本乐曲</span>
                                    <div class="ys-view-toggle" role="group" aria-label="乐曲视图切换">
                                        <button type="button" :class="{ 'is-on': wishSongView === 'grid' }" @click="wishSongView = 'grid'">缩略图</button>
                                        <button type="button" :class="{ 'is-on': wishSongView === 'list' }" @click="wishSongView = 'list'">列表</button>
                                    </div>
                                </div>

                                <div v-if="draft.wishlist.songs.length > 0" class="ys-selected-rows">
                                    <div v-for="(s, idx) in draft.wishlist.songs" :key="`${s.songId}-${s.levelIndex}-${idx}`" class="ys-selected-row">
                                        <span>{{ s.title }}（{{ diffZh(s.levelIndex) }} {{ s.level }}）</span>
                                        <div class="ys-row-actions">
                                            <button type="button" :disabled="idx === 0" @click="moveItem(draft.wishlist.songs, idx, -1)">↑</button>
                                            <button type="button" :disabled="idx === draft.wishlist.songs.length - 1" @click="moveItem(draft.wishlist.songs, idx, 1)">↓</button>
                                            <button type="button" class="is-remove" @click="draft.wishlist.songs.splice(idx, 1)">×</button>
                                        </div>
                                    </div>
                                </div>

                                <input v-model="wishSongSearch" type="text" class="ys-input" placeholder="搜索 CiRCLE 新曲（或输入曲名）…"/>

                                <div v-if="wishSongView === 'grid'" class="ys-song-thumb-wrap">
                                    <div class="ys-grid-scroll is-songs">
                                        <div class="ys-song-thumb-grid">
                                            <div
                                                v-for="song in filteredCircleSongs"
                                                :key="song.id"
                                                class="ys-song-tile"
                                                :class="{ 'is-on': isWishlistSongSelected(song.id) }"
                                            >
                                                <button
                                                    type="button"
                                                    class="ys-song-tile-btn"
                                                    @click="onCircleSongTileClick(song)"
                                                >
                                                    <div class="ys-song-tile-cover">
                                                        <fallback-image
                                                            :key="`cig-${song.id}`"
                                                            :src="[song.cover, '/assets/maimai/cover/0.png']"
                                                            fallback="/assets/maimai/cover/0.png"
                                                            loading="lazy"
                                                            decoding="async"
                                                            alt=""
                                                        />
                                                        <span v-if="isWishlistSongSelected(song.id)" class="ys-tile-check">✓</span>
                                                        <span class="ys-tile-badge" :class="{ 'has-remas': Boolean(getReMasterChart(song)) }">
                                                            {{ getReMasterChart(song) ? '紫/白' : (getMasterChart(song)?.level ?? '') }}
                                                        </span>
                                                    </div>
                                                    <div class="ys-song-tile-title" :title="song.title">{{ song.title }}</div>
                                                </button>

                                                <div v-if="pendingReMasterSongId === song.id && getReMasterChart(song)" class="ys-tile-diff-overlay">
                                                    <button
                                                        v-if="getMasterChart(song)"
                                                        type="button"
                                                        class="ys-overlay-diff is-mas"
                                                        :class="{ 'is-picked': isWishlistChartSelected(song.id, getMasterChart(song)!.levelIndex) }"
                                                        @click.stop="pickCircleSongDiff(song, getMasterChart(song)!)"
                                                    >紫谱 {{ getMasterChart(song)!.level }}</button>
                                                    <button
                                                        type="button"
                                                        class="ys-overlay-diff is-remas"
                                                        :class="{ 'is-picked': isWishlistChartSelected(song.id, getReMasterChart(song)!.levelIndex) }"
                                                        @click.stop="pickCircleSongDiff(song, getReMasterChart(song)!)"
                                                    >白谱 {{ getReMasterChart(song)!.level }}</button>
                                                    <button
                                                        type="button"
                                                        class="ys-overlay-cancel"
                                                        @click.stop="pendingReMasterSongId = null"
                                                    >取消</button>
                                                </div>
                                            </div>
                                        </div>
                                    </div>
                                    <button
                                        v-if="filteredCircleSongs.length < matchedCircleSongs.length"
                                        type="button"
                                        class="ys-load-more"
                                        @click="circleSongLimit += 24"
                                    >加载更多（已显示 {{ filteredCircleSongs.length }} / {{ matchedCircleSongs.length }}）</button>
                                    <div v-if="filteredCircleSongs.length === 0" class="ys-empty-hint">暂无匹配 CiRCLE 曲目</div>
                                </div>

                                <div v-else class="ys-picker-list is-compact">
                                    <div
                                        v-for="song in filteredCircleSongs"
                                        :key="song.id"
                                        class="ys-picker-wish-row"
                                        :class="{ 'is-on': isWishlistSongSelected(song.id) }"
                                    >
                                        <div class="ys-picker-thumb">
                                            <fallback-image
                                                :key="`ci-${song.id}`"
                                                :src="[song.cover, '/assets/maimai/cover/0.png']"
                                                fallback="/assets/maimai/cover/0.png"
                                                loading="lazy"
                                                decoding="async"
                                                alt=""
                                            />
                                        </div>
                                        <div class="ys-picker-meta">
                                            <div class="ys-picker-title">{{ song.title }}</div>
                                            <div class="ys-picker-sub">{{ song.version }} · {{ song.type }}</div>
                                        </div>
                                        <div class="ys-wish-diff-btns">
                                            <button
                                                v-if="getMasterChart(song)"
                                                type="button"
                                                class="ys-diff-pick"
                                                :class="{ 'is-picked': isWishlistChartSelected(song.id, getMasterChart(song)!.levelIndex) }"
                                                :style="{ '--dc': DIFF_COLORS[getMasterChart(song)!.levelIndex] }"
                                                @click="toggleWishlistSongChart(song, getMasterChart(song)!)"
                                            >紫 {{ getMasterChart(song)!.level }}</button>
                                            <button
                                                v-if="getReMasterChart(song)"
                                                type="button"
                                                class="ys-diff-pick"
                                                :class="{ 'is-picked': isWishlistChartSelected(song.id, getReMasterChart(song)!.levelIndex) }"
                                                :style="{ '--dc': DIFF_COLORS[4] }"
                                                @click="toggleWishlistSongChart(song, getReMasterChart(song)!)"
                                            >白 {{ getReMasterChart(song)!.level }}</button>
                                        </div>
                                    </div>
                                    <button
                                        v-if="filteredCircleSongs.length < matchedCircleSongs.length"
                                        type="button"
                                        class="ys-load-more"
                                        @click="circleSongLimit += 24"
                                    >加载更多（已显示 {{ filteredCircleSongs.length }} / {{ matchedCircleSongs.length }}）</button>
                                    <div v-if="filteredCircleSongs.length === 0" class="ys-empty-hint">暂无匹配 CiRCLE 曲目</div>
                                </div>
                            </div>
                        </div>

                        <!-- Accordion 2: Wishlist Areas -->
                        <div class="ys-accordion" :class="{ 'is-open': wishOpen.areas }">
                            <button
                                type="button"
                                class="ys-accordion-head"
                                :aria-expanded="wishOpen.areas"
                                @click="wishOpen.areas = !wishOpen.areas"
                            >
                                <div class="ys-accordion-title-wrap">
                                    <span class="ys-accordion-title">想玩的 CiRCLE 区域</span>
                                    <span class="ys-accordion-badge" :class="{ 'is-filled': draft.wishlist.areas.length > 0 }">
                                        {{ draft.wishlist.areas.length > 0 ? `已选 ${draft.wishlist.areas.length}/3 ✓` : '0/3 · 选填' }}
                                    </span>
                                </div>
                                <span class="ys-chevron" aria-hidden="true">▾</span>
                            </button>

                            <div v-if="wishOpen.areas" class="ys-accordion-body">
                                <div v-if="draft.wishlist.areas.length > 0" class="ys-selected-rows">
                                    <div v-for="(a, idx) in draft.wishlist.areas" :key="`${a.id}-${idx}`" class="ys-selected-row">
                                        <span>{{ a.name }}<template v-if="a.id"> #{{ a.id }}</template></span>
                                        <div class="ys-row-actions">
                                            <button type="button" :disabled="idx === 0" @click="moveItem(draft.wishlist.areas, idx, -1)">↑</button>
                                            <button type="button" :disabled="idx === draft.wishlist.areas.length - 1" @click="moveItem(draft.wishlist.areas, idx, 1)">↓</button>
                                            <button type="button" class="is-remove" @click="draft.wishlist.areas.splice(idx, 1)">×</button>
                                        </div>
                                    </div>
                                </div>

                                <input v-model="wishAreaSearch" type="text" class="ys-input" placeholder="筛选 CiRCLE 区域（如 蔚蓝档案 / 高天原）…"/>

                                <div class="ys-grid-scroll is-compact">
                                    <div class="ys-area-grid">
                                        <button
                                            v-for="area in filteredCircleAreas"
                                            :key="area.id"
                                            type="button"
                                            class="ys-area-pick"
                                            :class="{ 'is-on': draft.wishlist.areas.some(a => a.id === area.id && a.name === area.name) }"
                                            @click="toggleWishlistArea(area)"
                                        >
                                            <img v-if="area.iconUrl" :src="area.iconUrl" alt="" loading="lazy" decoding="async" class="ys-area-pick-icon"/>
                                            <div class="ys-area-pick-text">
                                                <span>{{ area.name }}</span>
                                                <small v-if="area.id">#{{ area.id }}</small>
                                            </div>
                                        </button>
                                    </div>
                                </div>

                                <div class="ys-inline-row">
                                    <input v-model="customAreaName" type="text" class="ys-input" placeholder="或手动补充 CiRCLE 区域名"/>
                                    <button type="button" class="ys-btn-subtle" @click="addCustomArea">添加</button>
                                </div>
                            </div>
                        </div>

                        <!-- Accordion 3: Target Plates -->
                        <div class="ys-accordion" :class="{ 'is-open': wishOpen.targetPlates }">
                            <button
                                type="button"
                                class="ys-accordion-head"
                                :aria-expanded="wishOpen.targetPlates"
                                @click="wishOpen.targetPlates = !wishOpen.targetPlates"
                            >
                                <div class="ys-accordion-title-wrap">
                                    <span class="ys-accordion-title">想取得的牌子</span>
                                    <span class="ys-accordion-badge" :class="{ 'is-filled': draft.wishlist.targetPlates.length > 0 }">
                                        {{ draft.wishlist.targetPlates.length > 0 ? `已选 ${draft.wishlist.targetPlates.length}/5 ✓` : '0/5 · 选填' }}
                                    </span>
                                </div>
                                <span class="ys-chevron" aria-hidden="true">▾</span>
                            </button>

                            <div v-if="wishOpen.targetPlates" class="ys-accordion-body">
                                <div v-if="draft.wishlist.targetPlates.length > 0" class="ys-selected-chips">
                                    <div v-for="(key, idx) in draft.wishlist.targetPlates" :key="key" class="ys-order-chip">
                                        <span>{{ key }}</span>
                                        <button type="button" :disabled="idx === 0" @click="moveItem(draft.wishlist.targetPlates, idx, -1)">‹</button>
                                        <button type="button" :disabled="idx === draft.wishlist.targetPlates.length - 1" @click="moveItem(draft.wishlist.targetPlates, idx, 1)">›</button>
                                        <button type="button" class="is-remove" @click="toggleTargetPlate(key)">×</button>
                                    </div>
                                </div>
                                <div class="ys-inline-row">
                                    <input v-model="targetPlateSearch" type="text" class="ys-input" placeholder="筛选想拿的牌子（如 彩舞舞 / 祝将）"/>
                                    <select v-model="targetPlateTierFilter" class="ys-input ys-select-narrow">
                                        <option value="all">全部</option>
                                        <option value="next">CiRCLE</option>
                                        <option value="舞舞">舞舞</option>
                                        <option value="神">神</option>
                                        <option value="将">将</option>
                                        <option value="极">极</option>
                                        <option value="霸者">霸者</option>
                                    </select>
                                </div>
                                <div class="ys-grid-scroll is-compact">
                                    <div class="ys-plate-picker-grid">
                                        <button
                                            v-for="p in filteredTargetPlateOptions"
                                            :key="p.key"
                                            type="button"
                                            class="ys-plate-pick"
                                            :class="{ 'is-on': draft.wishlist.targetPlates.includes(p.key) }"
                                            @click="toggleTargetPlate(p.key)"
                                        >
                                            <div class="ys-plate-pick-img">
                                                <img :src="p.image" :alt="p.key" loading="lazy"/>
                                            </div>
                                            <div class="ys-plate-pick-meta">
                                                <span>{{ p.key }}</span>
                                                <small v-if="p.isNextVersion">新版本</small>
                                            </div>
                                        </button>
                                    </div>
                                </div>
                            </div>
                        </div>

                        <!-- Accordion 4: Wishlist Collections (Trophy / Frame / Icon) -->
                        <div class="ys-accordion" :class="{ 'is-open': wishOpen.collections }">
                            <button
                                type="button"
                                class="ys-accordion-head"
                                :aria-expanded="wishOpen.collections"
                                @click="wishOpen.collections = !wishOpen.collections"
                            >
                                <div class="ys-accordion-title-wrap">
                                    <span class="ys-accordion-title">想取得的收藏品（称号 / 背景 / 头像）</span>
                                    <span class="ys-accordion-badge" :class="{ 'is-filled': wishlistCollectionCount > 0 }">
                                        {{ wishlistCollectionCount > 0 ? `已选 ${wishlistCollectionCount} 项 ✓` : '0/3 · 选填' }}
                                    </span>
                                </div>
                                <span class="ys-chevron" aria-hidden="true">▾</span>
                            </button>

                            <div v-if="wishOpen.collections" class="ys-accordion-body">
                                <div class="ys-segmented">
                                    <button type="button" :class="{ 'is-on': collectionTab === 'trophy' }" @click="collectionTab = 'trophy'">称号</button>
                                    <button type="button" :class="{ 'is-on': collectionTab === 'frame' }" @click="collectionTab = 'frame'">背景</button>
                                    <button type="button" :class="{ 'is-on': collectionTab === 'icon' }" @click="collectionTab = 'icon'">头像</button>
                                </div>

                                <div class="ys-inline-row">
                                    <input
                                        v-model="collectionSearch"
                                        type="text"
                                        class="ys-input"
                                        :placeholder="collectionTab === 'trophy' ? '搜索称号名、解锁条件或 ID…' : '搜索收藏品名称或 ID…'"
                                    />
                                    <select v-model="collectionScopeFilter" class="ys-input ys-select-narrow">
                                        <option value="all">全部来源</option>
                                        <option value="circle">CiRCLE</option>
                                        <option value="existing">既有</option>
                                    </select>
                                </div>

                                <div v-if="collectionTab === 'trophy'" class="ys-collection-box">
                                    <div class="ys-color-filter-row" role="group" aria-label="称号框色筛选">
                                        <button
                                            v-for="opt in trophyColorOptions"
                                            :key="opt.value"
                                            type="button"
                                            class="ys-color-chip"
                                            :class="{ 'is-on': trophyColorFilter === opt.value }"
                                            @click="trophyColorFilter = opt.value"
                                        >
                                            <i v-if="opt.dot" class="ys-color-dot" :class="`is-${opt.dot}`"></i>
                                            <span>{{ opt.label }}</span>
                                        </button>
                                    </div>

                                    <div v-if="draft.wishlist.trophy" class="ys-selected-trophy">
                                        <mai-trophy-plate
                                            :name="draft.wishlist.trophy.name"
                                            :color="draft.wishlist.trophy.color"
                                            size="sm"
                                            block
                                        />
                                        <button type="button" class="ys-link-danger" @click="draft.wishlist.trophy = null">清除</button>
                                    </div>

                                    <div class="ys-picker-count">共 {{ matchedTrophies.length }} 个称号</div>
                                    <div class="ys-picker-list is-trophy-list">
                                        <button
                                            v-for="t in filteredTrophies"
                                            :key="t.id"
                                            type="button"
                                            class="ys-picker-trophy-row"
                                            :class="{ 'is-on': draft.wishlist.trophy?.id === t.id && draft.wishlist.trophy?.name === t.name }"
                                            @click="draft.wishlist.trophy = { ...t }"
                                        >
                                            <mai-trophy-plate :name="t.name" :color="t.color" block/>
                                            <div v-if="t.description || t.id >= 600000" class="ys-trophy-row-meta">
                                                <span class="ys-trophy-row-desc">{{ t.description || `#${t.id}` }}</span>
                                                <em v-if="t.id >= 600000" class="ys-circle-tag">CiRCLE</em>
                                            </div>
                                        </button>
                                        <button
                                            v-if="filteredTrophies.length < matchedTrophies.length"
                                            type="button"
                                            class="ys-load-more"
                                            @click="collectionLimit += 40"
                                        >加载更多（已显示 {{ filteredTrophies.length }} / {{ matchedTrophies.length }}）</button>
                                        <div v-if="filteredTrophies.length === 0" class="ys-empty-hint">未找到匹配称号</div>
                                    </div>
                                </div>

                                <div v-else-if="collectionTab === 'frame'" class="ys-collection-box">
                                    <div v-if="draft.wishlist.frame" class="ys-selected-row">
                                        <span>已选背景：{{ draft.wishlist.frame.name }}</span>
                                        <button type="button" class="ys-link-danger" @click="draft.wishlist.frame = null">清除</button>
                                    </div>
                                    <div class="ys-picker-count">共 {{ matchedFrames.length }} 张背景</div>
                                    <div class="ys-picker-list is-compact">
                                        <button
                                            v-for="f in filteredFrames"
                                            :key="f.id"
                                            type="button"
                                            class="ys-picker-asset-row"
                                            :class="{ 'is-on': draft.wishlist.frame?.id === f.id }"
                                            @click="draft.wishlist.frame = { ...f }"
                                        >
                                            <div class="ys-asset-frame-thumb">
                                                <fallback-image
                                                    :key="`fr-${f.id}`"
                                                    :src="[...(f.imageUrl ? [f.imageUrl] : []), ...lxnsAssetSources('frame', f.id)]"
                                                    fallback=""
                                                    loading="lazy"
                                                    decoding="async"
                                                    alt=""
                                                />
                                            </div>
                                            <span class="ys-picker-asset-name">{{ f.name }}</span>
                                        </button>
                                        <button
                                            v-if="filteredFrames.length < matchedFrames.length"
                                            type="button"
                                            class="ys-load-more"
                                            @click="collectionLimit += 30"
                                        >加载更多（已显示 {{ filteredFrames.length }} / {{ matchedFrames.length }}）</button>
                                        <div v-if="filteredFrames.length === 0" class="ys-empty-hint">未找到匹配背景</div>
                                    </div>
                                </div>

                                <div v-else class="ys-collection-box">
                                    <div v-if="draft.wishlist.icon" class="ys-selected-row">
                                        <span>已选头像：{{ draft.wishlist.icon.name }}</span>
                                        <button type="button" class="ys-link-danger" @click="draft.wishlist.icon = null">清除</button>
                                    </div>
                                    <div class="ys-picker-count">共 {{ matchedIcons.length }} 个头像</div>
                                    <div class="ys-grid-scroll is-compact">
                                        <div class="ys-icon-picker-grid">
                                            <button
                                                v-for="ic in filteredIcons"
                                                :key="ic.id"
                                                type="button"
                                                class="ys-icon-pick"
                                                :class="{ 'is-on': draft.wishlist.icon?.id === ic.id }"
                                                @click="draft.wishlist.icon = { ...ic }"
                                            >
                                                <div class="ys-icon-thumb">
                                                    <fallback-image
                                                        :key="`ic-${ic.id}`"
                                                        :src="[...(ic.imageUrl ? [ic.imageUrl] : []), ...lxnsAssetSources('icon', ic.id)]"
                                                        fallback=""
                                                        loading="lazy"
                                                        decoding="async"
                                                        alt=""
                                                    />
                                                </div>
                                                <span>{{ ic.name }}</span>
                                            </button>
                                        </div>
                                    </div>
                                    <button
                                        v-if="filteredIcons.length < matchedIcons.length"
                                        type="button"
                                        class="ys-load-more"
                                        @click="collectionLimit += 36"
                                    >加载更多（已显示 {{ filteredIcons.length }} / {{ matchedIcons.length }}）</button>
                                    <div v-if="filteredIcons.length === 0" class="ys-empty-hint">未找到匹配头像</div>
                                </div>
                            </div>
                        </div>
                    </div>
                </div>

                <!-- PC Inspector Sticky Footer Stepper -->
                <footer v-if="!isMobileViewport" class="ys-desktop-foot">
                    <button
                        type="button"
                        class="ys-btn-ghost"
                        :disabled="activeStep === 'profile'"
                        @click="goPrevStep"
                    >← 上一步</button>

                    <button
                        v-if="activeStep !== 'wishlist'"
                        type="button"
                        class="ys-btn-primary ys-foot-grow"
                        @click="goNextStep"
                    >{{ linearNextLabel }}</button>
                    <button
                        v-else
                        type="button"
                        class="ys-btn-accent ys-foot-grow"
                        :disabled="exporting"
                        @click="exportPng"
                    >{{ exportCtaText }}</button>
                </footer>
            </aside>
        </main>

        <!-- Mobile Single-Row Fixed Wizard Bottom Bar (Auto-hidden while soft keyboard is open) -->
        <footer
            v-if="isMobileViewport && !isKeyboardOpen"
            class="ys-mobile-dock"
        >
            <!-- Step 5: Preview & Export -->
            <template v-if="activeStep === 'preview'">
                <button
                    type="button"
                    class="ys-btn-ghost ys-dock-side"
                    @click="goToStep(lastEditStep)"
                >← 修改</button>
                <button
                    type="button"
                    class="ys-btn-accent ys-dock-main"
                    :disabled="exporting"
                    @click="exportPng"
                >{{ exportCtaText }}</button>
            </template>

            <!-- Returning / Revisiting after preview: 1-tap return to preview -->
            <template v-else-if="visitedPreview">
                <button
                    v-if="activeStep !== 'wishlist'"
                    type="button"
                    class="ys-btn-ghost ys-dock-side"
                    @click="goNextStep"
                >下一步</button>
                <button
                    v-else
                    type="button"
                    class="ys-btn-ghost ys-dock-side"
                    @click="goPrevStep"
                >← 上一步</button>
                <button
                    type="button"
                    class="ys-btn-accent ys-dock-main"
                    @click="goToStep('preview')"
                >回预览出图 ✓</button>
            </template>

            <!-- First-time Linear Wizard (Steps 1-4) -->
            <template v-else>
                <button
                    v-if="activeStep !== 'profile'"
                    type="button"
                    class="ys-btn-ghost ys-dock-back"
                    aria-label="上一步"
                    @click="goPrevStep"
                >‹</button>
                <button
                    type="button"
                    class="ys-dock-main"
                    :class="activeStep === 'profile' && isGuestCompletelyEmpty ? 'ys-btn-ghost' : 'ys-btn-primary'"
                    @click="goNextStep"
                >{{ linearNextLabel }}</button>
            </template>
        </footer>

        <!-- PNG Export Preview Modal (Mobile / QQ Browser Adapted) -->
        <div v-if="exportedPngUrl" class="ys-modal-backdrop" @click.self="closeExportModal">
            <div class="ys-modal">
                <div class="ys-modal-head">
                    <h3>高清 PNG 已生成</h3>
                    <button type="button" class="ys-btn-ghost" @click="closeExportModal">关闭</button>
                </div>

                <div class="ys-modal-banner" :class="hasSession ? 'is-ok' : 'is-info'">
                    <template v-if="isMobileViewport && hasSession">
                        ✓ 已同步至 Bot（回群发「mai 版本总结」亦可直接出图）· 长按下方图片保存到相册（直链 15 分钟内有效）
                    </template>
                    <template v-else-if="isMobileViewport">
                        长按下方图片即可保存到相册（直链 15 分钟内有效）
                    </template>
                    <template v-else-if="hasSession">
                        ✓ 草稿已同步至 Bot（回群发「mai 版本总结」亦可直接出图），可点击下方按钮下载原图（直链 15 分钟内有效）
                    </template>
                    <template v-else>
                        点击下方按钮下载高清 PNG 原图（直链 15 分钟内有效）
                    </template>
                </div>

                <div class="ys-modal-preview">
                    <img :src="exportedPngUrl" alt="舞萌DX 2026 版本总结"/>
                </div>

                <div class="ys-modal-foot">
                    <template v-if="isMobileViewport">
                        <a
                            :href="exportedPngUrl"
                            target="_blank"
                            rel="noopener"
                            class="ys-btn-ghost"
                        >新窗口打开原图</a>
                        <button type="button" class="ys-btn-primary ys-modal-full-btn" @click="closeExportModal">
                            完成关闭
                        </button>
                    </template>
                    <template v-else>
                        <button type="button" class="ys-btn-ghost" @click="closeExportModal">关闭</button>
                        <a :href="exportedPngDownloadUrl || exportedPngUrl" download="maimai-dx-2026-summary.png" class="ys-btn-primary">
                            下载 PNG 图片
                        </a>
                    </template>
                </div>
            </div>
        </div>
    </div>
</template>

<script setup lang="ts">
import {computed, nextTick, onMounted, onUnmounted, reactive, ref, watch} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {host, maimai_alternativeCover} from '@/GlobalVars'
import FallbackImage from '@/components/utils/FallbackImage.vue'
import MaiTrophyPlate from '@/components/maimai/partial/MaiTrophyPlate.vue'
import YearSummaryPoster from '@/components/maimai/partial/YearSummaryPoster.vue'
import {
    buildStaticPlateCatalog,
    calcRa,
    calcRank,
    CircleCatalogChart,
    CircleCatalogSong,
    CnSongSearchItem,
    createDemoDraft,
    createEmptyDraft,
    DEFAULT_HERO_PRESETS,
    DIFF_COLORS,
    DIFF_NAMES_ZH,
    EditorSectionKey,
    lxnsAssetSources,
    YearSummaryCatalogPayload,
    YearSummaryDraft,
    YearSummaryHeroPreset,
    YearSummaryPlateCatalogItem,
    YearSummaryScoreOption,
    YearSummarySessionPayload,
    YearSummaryWishlistArea,
} from '@/components/maimai/utils/year_summary_t'

type WizardStepKey = 'profile' | 'highlights' | 'plates' | 'wishlist' | 'preview'
type DesktopStepKey = Exclude<WizardStepKey, 'preview'>

const LOCAL_DRAFT_STORAGE_KEY = 'marisa_ys2026_draft_v1'
const LOCAL_DRAFT_MAX_AGE_MS = 7 * 24 * 60 * 60 * 1000

const route = useRoute()
const initialQueryToken = typeof route.query.token === 'string' ? route.query.token.trim() : ''
const hasSession = ref<boolean>(Boolean(initialQueryToken))
const isDemoMode = route.query.demo === '1'
const initialLoadDone = ref(false)
const pendingLocalDraft = ref<YearSummaryDraft | null>(null)
let localDraftSaveTimer: ReturnType<typeof setTimeout> | null = null

const draft = ref<YearSummaryDraft>(isDemoMode ? createDemoDraft() : createEmptyDraft())
const playerScores = ref<YearSummaryScoreOption[]>(
    isDemoMode
        ? (draft.value.highlightSongs.filter(Boolean) as NonNullable<YearSummaryDraft['highlightSongs'][number]>[]).map(s => ({
            songId: s.songId,
            title: s.title,
            type: s.type,
            levelIndex: s.levelIndex,
            level: s.level,
            constant: s.constant,
            achievement: s.achievement,
            rank: s.rank,
            rating: s.rating,
            dxScore: s.dxScore,
            maxDx: s.maxDx,
            fc: s.fc,
            fs: s.fs,
        }))
        : []
)
const sessionPlates = ref<YearSummaryPlateCatalogItem[]>([])
const catalog = ref<YearSummaryCatalogPayload>({
    hasLocalCircleCatalog: false,
    circleSongs: [],
    circleAreas: [
        {id: 600001, name: 'CiRCLE区域', jpName: 'CiRCLEちほー'},
        {id: 600002, name: '可爱区域2', jpName: 'キュートちほー2'},
        {id: 600003, name: '高天原区域2', jpName: 'タカマガハラちほー2'},
        {id: 600004, name: '7sRef区域5', jpName: '7sRefちほー5'},
        {id: 600051, name: '蔚蓝档案区域', jpName: 'ブルーアーカイブちほー'},
    ],
    trophies: [],
    frames: [],
    icons: [],
    allPlates: buildStaticPlateCatalog(),
    cnSongs: [],
    heroPresets: DEFAULT_HERO_PRESETS,
})

// Wizard & navigation state
const isMobileViewport = ref(typeof window !== 'undefined' ? window.innerWidth < 1024 : false)
const activeStep = ref<WizardStepKey>('profile')
const lastEditStep = ref<DesktopStepKey>('wishlist')
const profileSubFocus = ref<'profile' | 'timeline'>('profile')
const hasSavedDraft = ref(false)
const visitedPreview = ref(false)
const profileDetailsOpen = ref(!isDemoMode && !hasSession.value)
const highlightScoreDetailsOpen = ref(false)
const wishOpen = reactive({
    songs: false,
    areas: false,
    targetPlates: false,
    collections: false,
})

const activeHighlightIdx = ref(0)
let skipNextScrollReset = false
const showPosterPreview = computed(() => !isMobileViewport.value || activeStep.value === 'preview')
const saving = ref(false)
const exporting = ref(false)
const lookingUp = ref(false)
const exportedPngUrl = ref<string | null>(null)
const exportedPngDownloadUrl = ref<string | null>(null)
const bannerNotice = ref<{ tone: 'info' | 'ok' | 'err'; text: string } | null>(null)
const pickToast = ref('')
let pickToastTimer: ReturnType<typeof setTimeout> | null = null

// Soft keyboard detection (debounced focusout)
const isKeyboardOpen = ref(false)
let keyboardBlurTimer: ReturnType<typeof setTimeout> | null = null

const guestSource = ref<'lxns' | 'divingfish'>('lxns')
const guestQuery = ref('')

const songPickerSource = ref<'scores' | 'all'>('scores')
const songPickerLimit = ref(40)
const highlightSearch = ref('')
const plateSearch = ref('')
const plateTierFilter = ref('all')
const wishSongSearch = ref('')
const wishSongView = ref<'grid' | 'list'>('grid')
const pendingReMasterSongId = ref<number | null>(null)
const circleSongLimit = ref(18)
const wishAreaSearch = ref('')
const customAreaName = ref('')
const collectionTab = ref<'trophy' | 'frame' | 'icon'>('trophy')
const collectionSearch = ref('')
const collectionScopeFilter = ref<'all' | 'circle' | 'existing'>('all')
const trophyColorFilter = ref<'all' | 'Rainbow' | 'Gold' | 'Silver' | 'Bronze' | 'Normal'>('all')
const collectionLimit = ref(40)
const targetPlateSearch = ref('')
const targetPlateTierFilter = ref('all')

const trophyColorOptions: { value: 'all' | 'Rainbow' | 'Gold' | 'Silver' | 'Bronze' | 'Normal'; label: string; dot?: string }[] = [
    {value: 'all', label: '全部'},
    {value: 'Rainbow', label: '虹', dot: 'rainbow'},
    {value: 'Gold', label: '金', dot: 'gold'},
    {value: 'Silver', label: '银', dot: 'silver'},
    {value: 'Bronze', label: '铜', dot: 'bronze'},
    {value: 'Normal', label: '普通', dot: 'normal'},
]

const stageRef = ref<HTMLElement | null>(null)
const posterBoxRef = ref<HTMLElement | null>(null)
const panelBodyRef = ref<HTMLElement | null>(null)
const playCountGroupRef = ref<HTMLElement | null>(null)
const posterScale = ref(0.72)
const posterNaturalHeight = ref(1800)

const mobileSteps: { key: WizardStepKey; shortLabel: string }[] = [
    {key: 'profile', shortLabel: '1 档案'},
    {key: 'highlights', shortLabel: '2 曲目'},
    {key: 'plates', shortLabel: '3 牌子'},
    {key: 'wishlist', shortLabel: '4 展望'},
    {key: 'preview', shortLabel: '5 出图'},
]

const desktopSteps: { key: DesktopStepKey; shortLabel: string }[] = [
    {key: 'profile', shortLabel: '1 档案'},
    {key: 'highlights', shortLabel: '2 曲目'},
    {key: 'plates', shortLabel: '3 牌子'},
    {key: 'wishlist', shortLabel: '4 展望'},
]

const stepOrder: WizardStepKey[] = ['profile', 'highlights', 'plates', 'wishlist', 'preview']

const danOptions = [
    {value: 1, label: '初段'}, {value: 2, label: '二段'}, {value: 3, label: '三段'}, {value: 4, label: '四段'},
    {value: 5, label: '五段'}, {value: 6, label: '六段'}, {value: 7, label: '七段'}, {value: 8, label: '八段'},
    {value: 9, label: '九段'}, {value: 10, label: '十段'},
    {value: 12, label: '真初段'}, {value: 13, label: '真二段'}, {value: 14, label: '真三段'}, {value: 15, label: '真四段'},
    {value: 16, label: '真五段'}, {value: 17, label: '真六段'}, {value: 18, label: '真七段'}, {value: 19, label: '真八段'},
    {value: 20, label: '真九段'}, {value: 21, label: '真十段'}, {value: 22, label: '真皆传'}, {value: 23, label: '里皆传'},
]

const mergedPlates = computed(() =>
    sessionPlates.value.length > 0 ? sessionPlates.value : catalog.value.allPlates
)

const availableHeroPresets = computed<YearSummaryHeroPreset[]>(() => {
    const base = catalog.value.heroPresets?.length ? [...catalog.value.heroPresets] : [...DEFAULT_HERO_PRESETS]
    const playerFrame = draft.value.player.frameId
    if (playerFrame && !base.some(x => x.frameId === playerFrame)) {
        base.unshift({frameId: playerFrame, label: '当前装备背景'})
    }
    return base
})

const statusLine = computed(() => {
    if (draft.value.player.source === 'lxns') return '落雪已自动同步'
    if (draft.value.player.source === 'divingfish') return '水鱼已载入 · 推荐落雪'
    return hasSession.value ? 'Bot 会话已连接' : '在线填表模式'
})

const syncDotClass = computed(() => {
    if (draft.value.player.source === 'lxns') return 'is-ok'
    if (draft.value.player.source === 'divingfish' || hasSession.value) return 'is-info'
    return 'is-muted'
})

const posterActiveSection = computed<EditorSectionKey | null>(() => {
    if (activeStep.value === 'preview') return null
    if (activeStep.value === 'profile') return profileSubFocus.value
    return activeStep.value
})

const isAutoSyncedProfile = computed(() =>
    draft.value.player.source === 'lxns' && Boolean(draft.value.player.nickname?.trim())
)

const hasProfileSummary = computed(() =>
    Boolean(draft.value.player.nickname?.trim() || draft.value.player.currentRating > 0)
)

const isGuestCompletelyEmpty = computed(() =>
    !hasSession.value && !draft.value.player.nickname?.trim() && !draft.value.player.currentRating
)

const profileIconSources = computed(() => lxnsAssetSources('icon', draft.value.player.iconId))
const profileMonogram = computed(() => (draft.value.player.nickname?.trim() || 'M').slice(0, 1).toUpperCase())
const displayEndRating = computed(() => draft.value.timeline.endRating ?? (draft.value.player.currentRating || null))

const ratingRangeSummary = computed(() => {
    const start = draft.value.timeline.startRating
    const end = displayEndRating.value
    if (start == null || end == null) return ''
    const diff = end - start
    const sign = diff >= 0 ? `+${diff}` : String(diff)
    return `${start} → ${end} (${sign})`
})

const selectedHighlightCount = computed(() =>
    (draft.value.highlightSongs ?? []).filter(Boolean).length
)

const wishlistCollectionCount = computed(() =>
    Number(Boolean(draft.value.wishlist.trophy))
    + Number(Boolean(draft.value.wishlist.frame))
    + Number(Boolean(draft.value.wishlist.icon))
)

const wishlistFilledCount = computed(() =>
    Number(Boolean(draft.value.wishlist.message?.trim()))
    + Number(draft.value.wishlist.targetRating != null)
    + Number(draft.value.wishlist.songs.length > 0)
    + Number(draft.value.wishlist.areas.length > 0)
    + Number(draft.value.wishlist.targetPlates.length > 0)
    + Number(wishlistCollectionCount.value > 0)
)

const stepDone = computed<Record<WizardStepKey, boolean>>(() => ({
    profile: hasProfileSummary.value,
    highlights: selectedHighlightCount.value > 0,
    plates: draft.value.achievedPlates.length > 0,
    wishlist: wishlistFilledCount.value > 0,
    preview: visitedPreview.value,
}))

const exportCtaText = computed(() => {
    if (exporting.value) return '渲染中…'
    return hasSession.value ? '保存并生成高清 PNG' : '生成高清 PNG'
})

const linearNextLabel = computed(() => {
    if (activeStep.value === 'profile') {
        return isGuestCompletelyEmpty.value ? '暂不载入，手动继续 →' : '下一步：选代表曲 →'
    }
    if (activeStep.value === 'highlights') {
        return selectedHighlightCount.value > 0
            ? `下一步：2026 牌子 (已选 ${selectedHighlightCount.value} 首) →`
            : '跳过，去选牌子 →'
    }
    if (activeStep.value === 'plates') {
        return draft.value.achievedPlates.length > 0
            ? `下一步：CiRCLE 展望 (已选 ${draft.value.achievedPlates.length} 枚) →`
            : '今年没拿牌，下一步 →'
    }
    return isMobileViewport.value ? '完成，预览我的总结图 →' : exportCtaText.value
})

const targetRatingDeltaText = computed(() => {
    const target = draft.value.wishlist.targetRating
    const cur = displayEndRating.value
    if (target == null || cur == null) return ''
    const diff = target - cur
    if (diff > 0) return `比当前 +${diff}`
    if (diff === 0) return '与当前持平'
    return `比当前 ${diff}`
})

const currentHighlightSong = computed(() => draft.value.highlightSongs[activeHighlightIdx.value] ?? null)

const matchedPlayerScores = computed(() => {
    const q = highlightSearch.value.trim().toLowerCase()
    return q
        ? playerScores.value.filter(s => s.title.toLowerCase().includes(q) || String(s.songId).includes(q))
        : playerScores.value
})

const filteredPlayerScores = computed(() => matchedPlayerScores.value.slice(0, songPickerLimit.value))

const matchedCnSongs = computed(() => {
    const q = highlightSearch.value.trim().toLowerCase()
    const source = catalog.value.cnSongs
    return q
        ? source.filter(s => s.title.toLowerCase().includes(q) || String(s.id).includes(q))
        : source
})

const filteredCnSongs = computed(() => matchedCnSongs.value.slice(0, songPickerLimit.value))

const filteredAchievedPlateOptions = computed(() => {
    const q = plateSearch.value.trim()
    const tier = plateTierFilter.value
    return [...mergedPlates.value]
        .filter(p => !p.isNextVersion)
        .filter(p => {
            if (tier === 'unlocked') return p.unlocked
            if (tier !== 'all') return p.tier === tier
            return true
        })
        .filter(p => !q || p.key.includes(q))
        .sort((a, b) => Number(b.unlocked) - Number(a.unlocked) || a.sortOrder - b.sortOrder)
})

const filteredTargetPlateOptions = computed(() => {
    const q = targetPlateSearch.value.trim()
    const tier = targetPlateTierFilter.value
    return mergedPlates.value
        .filter(p => {
            if (tier === 'next') return Boolean(p.isNextVersion)
            if (tier !== 'all') return p.tier === tier
            return true
        })
        .filter(p => !q || p.key.includes(q))
})

const matchedCircleSongs = computed(() => {
    const q = wishSongSearch.value.trim().toLowerCase()
    return q
        ? catalog.value.circleSongs.filter(s => s.title.toLowerCase().includes(q) || s.artist.toLowerCase().includes(q) || String(s.id).includes(q))
        : catalog.value.circleSongs
})

const filteredCircleSongs = computed(() => matchedCircleSongs.value.slice(0, circleSongLimit.value))

const filteredCircleAreas = computed(() => {
    const q = wishAreaSearch.value.trim().toLowerCase()
    if (!q) return catalog.value.circleAreas
    return catalog.value.circleAreas.filter(a =>
        a.name.toLowerCase().includes(q) ||
        (a.jpName ?? '').toLowerCase().includes(q) ||
        String(a.id).includes(q)
    )
})

function matchesScope(id: number): boolean {
    if (collectionScopeFilter.value === 'circle') return id >= 600000
    if (collectionScopeFilter.value === 'existing') return id < 600000
    return true
}

const matchedTrophies = computed(() => {
    const q = collectionSearch.value.trim().toLowerCase()
    const color = trophyColorFilter.value
    return catalog.value.trophies.filter(t => {
        if (!matchesScope(t.id)) return false
        if (color !== 'all' && t.color !== color) return false
        if (!q) return true
        return t.name.toLowerCase().includes(q)
            || (t.description ?? '').toLowerCase().includes(q)
            || String(t.id).includes(q)
    })
})

const filteredTrophies = computed(() => matchedTrophies.value.slice(0, collectionLimit.value))

const matchedFrames = computed(() => {
    const q = collectionSearch.value.trim().toLowerCase()
    return catalog.value.frames.filter(f => {
        if (!matchesScope(f.id)) return false
        if (!q) return true
        return f.name.toLowerCase().includes(q) || String(f.id).includes(q)
    })
})

const filteredFrames = computed(() => matchedFrames.value.slice(0, collectionLimit.value))

const matchedIcons = computed(() => {
    const q = collectionSearch.value.trim().toLowerCase()
    return catalog.value.icons.filter(i => {
        if (!matchesScope(i.id)) return false
        if (!q) return true
        return i.name.toLowerCase().includes(q) || String(i.id).includes(q)
    })
})

const filteredIcons = computed(() => matchedIcons.value.slice(0, collectionLimit.value))

watch([highlightSearch, songPickerSource], () => {
    songPickerLimit.value = 40
})

watch(wishSongSearch, () => {
    circleSongLimit.value = 18
    pendingReMasterSongId.value = null
})

watch([collectionTab, collectionSearch, collectionScopeFilter, trophyColorFilter], () => {
    collectionLimit.value = 40
})

watch(activeStep, step => {
    if (step === 'preview') {
        visitedPreview.value = true
    } else {
        lastEditStep.value = step
    }
    nextTick(() => {
        if (skipNextScrollReset) {
            skipNextScrollReset = false
        } else if (isMobileViewport.value) {
            window.scrollTo({top: 0, behavior: 'auto'})
        } else {
            panelBodyRef.value?.scrollTo({top: 0, behavior: 'auto'})
        }
        measureStage()
    })
})

const stageWrapperStyle = computed(() => ({
    width: `${Math.round(1080 * posterScale.value)}px`,
    height: `${Math.round(posterNaturalHeight.value * posterScale.value)}px`,
}))

const stageScalerStyle = computed(() => ({
    transform: `scale(${posterScale.value})`,
    transformOrigin: 'top left',
}))

function diffZh(idx: number): string {
    return DIFF_NAMES_ZH[idx] ?? DIFF_NAMES_ZH[3]
}

function goToStep(step: WizardStepKey) {
    if (!isMobileViewport.value && step === 'preview') return
    activeStep.value = step
}

function goNextStep() {
    const maxIdx = isMobileViewport.value ? stepOrder.length - 1 : stepOrder.length - 2
    const idx = stepOrder.indexOf(activeStep.value)
    if (idx < maxIdx) {
        activeStep.value = stepOrder[idx + 1]
    }
}

function goPrevStep() {
    const idx = stepOrder.indexOf(activeStep.value)
    if (idx > 0) {
        activeStep.value = stepOrder[idx - 1]
    }
}

function selectSection(sec: EditorSectionKey) {
    if (sec === 'profile' || sec === 'timeline') {
        profileSubFocus.value = sec
        activeStep.value = 'profile'
        if (sec === 'profile') {
            profileDetailsOpen.value = true
        } else {
            skipNextScrollReset = true
            nextTick(() => {
                playCountGroupRef.value?.scrollIntoView({behavior: 'smooth', block: 'center'})
            })
        }
        return
    }
    activeStep.value = sec
}

function selectHighlightSlot(index: number) {
    activeStep.value = 'highlights'
    activeHighlightIdx.value = index
}

function onNullableInt(ev: Event, assign: (v: number | null) => void) {
    const raw = (ev.target as HTMLInputElement).value.trim()
    if (raw === '') {
        assign(null)
        return
    }
    const n = parseInt(raw, 10)
    assign(Number.isFinite(n) ? n : null)
}

function showPickToast(text: string) {
    pickToast.value = text
    if (pickToastTimer) clearTimeout(pickToastTimer)
    pickToastTimer = setTimeout(() => {
        pickToast.value = ''
        pickToastTimer = null
    }, 2800)
}

function ensureHighlightSlots() {
    while (draft.value.highlightSongs.length < 4) {
        draft.value.highlightSongs.push(null)
    }
}

function findNextEmptyHighlightSlot(fromIdx: number): number {
    for (let offset = 1; offset <= 3; offset++) {
        const candidate = (fromIdx + offset) % 4
        if (!draft.value.highlightSongs[candidate]) return candidate
    }
    return -1
}

function isScoreInHighlights(songId: number, levelIndex: number): boolean {
    return draft.value.highlightSongs.some(s => s && s.songId === songId && s.levelIndex === levelIndex)
}

function fillTop4Highlights() {
    if (playerScores.value.length === 0) return
    ensureHighlightSlots()
    const top = playerScores.value.slice(0, 4)
    top.forEach((score, idx) => {
        const existingTag = draft.value.highlightSongs[idx]?.tag ?? ''
        const existingPc = draft.value.highlightSongs[idx]?.playCount ?? null
        draft.value.highlightSongs[idx] = {
            ...score,
            tag: existingTag,
            playCount: existingPc,
        }
    })
    highlightScoreDetailsOpen.value = false
    activeHighlightIdx.value = 0
    showPickToast(`✓ 已填入高 RA 前 ${top.length} 首，可按需填写短评或点曲目替换`)
}

function pickScoreForHighlight(score: YearSummaryScoreOption) {
    ensureHighlightSlots()
    const filledIdx = activeHighlightIdx.value
    const existingTag = draft.value.highlightSongs[filledIdx]?.tag ?? ''
    draft.value.highlightSongs[filledIdx] = {
        ...score,
        tag: existingTag,
        playCount: null,
    }
    highlightScoreDetailsOpen.value = false
    const nextEmpty = findNextEmptyHighlightSlot(filledIdx)
    if (nextEmpty >= 0) {
        activeHighlightIdx.value = nextEmpty
        showPickToast(`✓ 已填入第 ${filledIdx + 1} 首：${score.title}（已自动切换到第 ${nextEmpty + 1} 槽位）`)
    } else {
        showPickToast(`✓ 已填入第 ${filledIdx + 1} 首：${score.title}（4 首已选满）`)
    }
}

function pickCnSongForHighlight(song: CnSongSearchItem, levelIdx: number) {
    ensureHighlightSlots()
    const filledIdx = activeHighlightIdx.value
    const existingTag = draft.value.highlightSongs[filledIdx]?.tag ?? ''
    const constant = song.constants[levelIdx] ?? 0
    const maxDx = song.maxDxList[levelIdx] ?? 0
    const ach = 100.5
    draft.value.highlightSongs[filledIdx] = {
        songId: song.id,
        title: song.title,
        type: song.type,
        levelIndex: levelIdx,
        level: song.levels[levelIdx] ?? '',
        constant,
        achievement: ach,
        rank: calcRank(ach),
        rating: calcRa(ach, constant),
        dxScore: Math.round(maxDx * 0.93),
        maxDx,
        fc: '',
        fs: '',
        tag: existingTag,
        playCount: null,
    }
    // Manual pick from full library defaults to 100.5%, so expand score fields for immediate editing
    highlightScoreDetailsOpen.value = true
    showPickToast(`✓ 已填入第 ${filledIdx + 1} 首：${song.title}，可在上方微调达成率`)
}

function recalcHighlight(idx: number) {
    const item = draft.value.highlightSongs[idx]
    if (!item) return
    item.achievement = Math.min(Math.max(Number(item.achievement) || 0, 0), 101)
    item.constant = Math.min(Math.max(Number(item.constant) || 0, 0), 16)
    item.rank = calcRank(item.achievement)
    item.rating = calcRa(item.achievement, item.constant)
}

function clearHighlightSlot(idx: number) {
    ensureHighlightSlots()
    draft.value.highlightSongs[idx] = null
}

function toggleAchievedPlate(key: string) {
    const list = draft.value.achievedPlates
    const i = list.indexOf(key)
    if (i >= 0) {
        list.splice(i, 1)
    } else if (list.length < 20) {
        list.push(key)
    }
}

function clearAchievedPlates() {
    draft.value.achievedPlates = []
}

function toggleTargetPlate(key: string) {
    const list = draft.value.wishlist.targetPlates
    const i = list.indexOf(key)
    if (i >= 0) {
        list.splice(i, 1)
    } else if (list.length < 5) {
        list.push(key)
    }
}

function getMasterChart(song: CircleCatalogSong): CircleCatalogChart | null {
    return song.charts.find(c => c.levelIndex === 3)
        ?? song.charts.filter(c => c.levelIndex < 4).slice(-1)[0]
        ?? song.charts[0]
        ?? null
}

function getReMasterChart(song: CircleCatalogSong): CircleCatalogChart | null {
    return song.charts.find(c => c.levelIndex === 4) ?? null
}

function isWishlistSongSelected(songId: number): boolean {
    return draft.value.wishlist.songs.some(s => s.songId === songId)
}

function isWishlistChartSelected(songId: number, levelIndex: number): boolean {
    return draft.value.wishlist.songs.some(s => s.songId === songId && s.levelIndex === levelIndex)
}

function toggleWishlistSongChart(song: CircleCatalogSong, chart: CircleCatalogChart) {
    const list = draft.value.wishlist.songs
    const idx = list.findIndex(s => s.songId === song.id && s.levelIndex === chart.levelIndex)
    if (idx >= 0) {
        list.splice(idx, 1)
        return
    }
    if (list.length >= 3) {
        bannerNotice.value = {tone: 'info', text: '想玩的乐曲最多选择 3 首，请先移除一首后再添加。'}
        return
    }
    list.push({
        songId: song.id,
        title: song.title,
        type: song.type,
        levelIndex: chart.levelIndex,
        level: chart.level,
        constant: chart.constant,
        coverUrl: song.cover,
        version: song.version,
    })
}

function onCircleSongTileClick(song: CircleCatalogSong) {
    const remas = getReMasterChart(song)
    if (remas) {
        pendingReMasterSongId.value = pendingReMasterSongId.value === song.id ? null : song.id
        return
    }
    pendingReMasterSongId.value = null
    const mas = getMasterChart(song)
    if (mas) toggleWishlistSongChart(song, mas)
}

function pickCircleSongDiff(song: CircleCatalogSong, chart: CircleCatalogChart) {
    toggleWishlistSongChart(song, chart)
    pendingReMasterSongId.value = null
}

function toggleWishlistArea(area: YearSummaryWishlistArea) {
    const list = draft.value.wishlist.areas
    const idx = list.findIndex(a => a.id === area.id && a.name === area.name)
    if (idx >= 0) {
        list.splice(idx, 1)
    } else if (list.length < 3) {
        list.push({...area})
    } else {
        bannerNotice.value = {tone: 'info', text: '想玩的区域最多选择 3 个。'}
    }
}

function addCustomArea() {
    const name = customAreaName.value.trim()
    if (!name) return
    if (draft.value.wishlist.areas.length >= 3) {
        bannerNotice.value = {tone: 'info', text: '想玩的区域最多选择 3 个。'}
        return
    }
    draft.value.wishlist.areas.push({id: 0, name})
    customAreaName.value = ''
}

function moveItem<T>(arr: T[], idx: number, delta: number) {
    const target = idx + delta
    if (target < 0 || target >= arr.length) return
    const [item] = arr.splice(idx, 1)
    arr.splice(target, 0, item)
}

async function runGuestLookup() {
    if (!guestQuery.value.trim()) return
    lookingUp.value = true
    bannerNotice.value = null
    try {
        const res = await axios.get(`${host}/MaiMaiYearSummary/GuestLookup`, {
            params: {source: guestSource.value, query: guestQuery.value.trim()},
        })
        if (res.data?.profile) {
            draft.value.player = {...draft.value.player, ...res.data.profile}
        }
        if (res.data?.timeline) {
            draft.value.timeline = {...draft.value.timeline, ...res.data.timeline}
        }
        if (Array.isArray(res.data?.scores)) {
            playerScores.value = res.data.scores
            songPickerSource.value = 'scores'
        }
        if (draft.value.player.source === 'lxns' && draft.value.player.nickname?.trim()) {
            profileDetailsOpen.value = false
        }
        bannerNotice.value = {tone: 'ok', text: `✓ 已载入玩家「${draft.value.player.nickname || guestQuery.value}」的资料。`}
    } catch (e) {
        const msg = axios.isAxiosError(e) && e.response?.data?.message ? e.response.data.message : '查询失败，请确认后端已启动或账号已公开。'
        bannerNotice.value = {tone: 'err', text: msg}
    } finally {
        lookingUp.value = false
    }
}

function stripTokenFromAddressBar() {
    if (typeof window === 'undefined') return
    try {
        const url = new URL(window.location.href)
        if (url.searchParams.has('token')) {
            url.searchParams.delete('token')
            const qs = url.searchParams.toString()
            const cleanUrl = url.pathname + (qs ? `?${qs}` : '') + url.hash
            window.history.replaceState(window.history.state, '', cleanUrl)
        }
    } catch {
        // Ignore history restrictions in embedded webviews
    }
}

function hasMeaningfulDraftContent(d: YearSummaryDraft | null | undefined): boolean {
    if (!d) return false
    return Boolean(
        d.player?.nickname?.trim()
        || (d.player?.currentRating ?? 0) > 0
        || d.timeline?.playCount != null
        || (d.highlightSongs ?? []).some(Boolean)
        || (d.achievedPlates ?? []).length > 0
        || d.wishlist?.message?.trim()
        || d.wishlist?.targetRating != null
        || (d.wishlist?.songs ?? []).length > 0
        || (d.wishlist?.areas ?? []).length > 0
        || (d.wishlist?.targetPlates ?? []).length > 0
        || d.wishlist?.trophy
        || d.wishlist?.frame
        || d.wishlist?.icon
    )
}

function readLocalDraft(): YearSummaryDraft | null {
    if (typeof window === 'undefined') return null
    try {
        const raw = window.localStorage.getItem(LOCAL_DRAFT_STORAGE_KEY)
        if (!raw) return null
        const parsed = JSON.parse(raw) as { updatedAt?: number; draft?: YearSummaryDraft }
        if (!parsed || typeof parsed.updatedAt !== 'number' || !parsed.draft) return null
        if (Date.now() - parsed.updatedAt > LOCAL_DRAFT_MAX_AGE_MS) {
            window.localStorage.removeItem(LOCAL_DRAFT_STORAGE_KEY)
            return null
        }
        const merged = {...createEmptyDraft(), ...parsed.draft}
        return hasMeaningfulDraftContent(merged) ? merged : null
    } catch {
        return null
    }
}

function persistLocalDraftNow() {
    if (typeof window === 'undefined' || isDemoMode || !initialLoadDone.value) return
    try {
        window.localStorage.setItem(LOCAL_DRAFT_STORAGE_KEY, JSON.stringify({
            updatedAt: Date.now(),
            draft: draft.value,
        }))
    } catch {
        // Ignore storage quota or private-mode errors
    }
}

function scheduleLocalDraftSave() {
    if (isDemoMode || !initialLoadDone.value) return
    if (localDraftSaveTimer) clearTimeout(localDraftSaveTimer)
    localDraftSaveTimer = setTimeout(() => {
        persistLocalDraftNow()
        localDraftSaveTimer = null
    }, 500)
}

function clearLocalDraftStorage() {
    if (typeof window === 'undefined') return
    try {
        window.localStorage.removeItem(LOCAL_DRAFT_STORAGE_KEY)
    } catch {
        // Ignore storage errors
    }
}

function restorePendingLocalDraft() {
    if (!pendingLocalDraft.value) return
    draft.value = pendingLocalDraft.value
    pendingLocalDraft.value = null
    bannerNotice.value = {tone: 'ok', text: '✓ 已恢复本机上次编辑的草稿。'}
    nextTick(measureStage)
}

function dismissPendingLocalDraft() {
    pendingLocalDraft.value = null
    clearLocalDraftStorage()
}

async function saveDraft() {
    if (!hasSession.value) return
    saving.value = true
    bannerNotice.value = null
    try {
        const res = await axios.post(`${host}/MaiMaiYearSummary/Save`, draft.value, {withCredentials: true})
        if (res.data?.draft) draft.value = res.data.draft
        hasSavedDraft.value = true
        pendingLocalDraft.value = null
        persistLocalDraftNow()
        bannerNotice.value = {tone: 'ok', text: '✓ 已保存到 Bot，回群发送「mai 版本总结」即可直接出图。'}
    } catch (e) {
        const msg = axios.isAxiosError(e) && e.response?.data?.message ? e.response.data.message : '保存失败，请稍后重试。'
        bannerNotice.value = {tone: 'err', text: msg}
    } finally {
        saving.value = false
    }
}

async function exportPng() {
    exporting.value = true
    bannerNotice.value = null
    try {
        const res = await axios.post<{
            ok: boolean
            imageUrl: string
            downloadUrl?: string
            expiresInSeconds?: number
        }>(
            `${host}/MaiMaiYearSummary/ExportPng`,
            {draft: draft.value},
            {withCredentials: true},
        )
        if (hasSession.value) hasSavedDraft.value = true
        pendingLocalDraft.value = null
        persistLocalDraftNow()
        closeExportModal()
        const origin = typeof window !== 'undefined' ? window.location.origin : ''
        exportedPngUrl.value = new URL(res.data.imageUrl, origin).toString()
        exportedPngDownloadUrl.value = res.data.downloadUrl
            ? new URL(res.data.downloadUrl, origin).toString()
            : exportedPngUrl.value
    } catch (e) {
        const msg = axios.isAxiosError(e) && e.response?.data?.message
            ? e.response.data.message
            : 'PNG 渲染失败：请确认已通过 QQ 获取有效编辑链接且后端服务正在运行。'
        bannerNotice.value = {tone: 'err', text: msg}
    } finally {
        exporting.value = false
    }
}

function closeExportModal() {
    if (exportedPngUrl.value) {
        if (exportedPngUrl.value.startsWith('blob:')) {
            URL.revokeObjectURL(exportedPngUrl.value)
        }
        exportedPngUrl.value = null
    }
    exportedPngDownloadUrl.value = null
}

function applySessionPayload(payload: Partial<YearSummarySessionPayload>) {
    if (!payload.draft) return
    draft.value = payload.draft
    playerScores.value = payload.playerScores ?? []
    sessionPlates.value = payload.allPlates ?? []
    hasSavedDraft.value = Boolean(payload.hasSavedDraft)
    hasSession.value = true
    profileDetailsOpen.value = !(draft.value.player.source === 'lxns' && Boolean(draft.value.player.nickname?.trim()))
    if (playerScores.value.length === 0) songPickerSource.value = 'all'
    if (hasSavedDraft.value) {
        visitedPreview.value = true
        if (isMobileViewport.value) {
            activeStep.value = 'preview'
        }
    }
}

async function loadInitialData() {
    const tasks: Promise<void>[] = []

    tasks.push(
        axios.get<YearSummaryCatalogPayload>(`${host}/MaiMaiYearSummary/Catalog`)
            .then(res => {
                if (res.data && Array.isArray(res.data.circleAreas)) {
                    catalog.value = res.data
                    return
                }
                throw new Error('non-api')
            })
            .catch(async () => {
                try {
                    const localRes = await axios.get('/assets/maimai/summary2026/circle_catalog.json')
                    const d = localRes.data
                    if (d && typeof d === 'object') {
                        const basePlates = buildStaticPlateCatalog()
                        const extraPlates = (d.plates ?? []).map((p: { key: string; kanji: string; tier: string; image: string }, idx: number) => ({
                            key: p.key,
                            kanji: p.kanji,
                            tier: p.tier,
                            image: p.image,
                            sortOrder: basePlates.length + idx,
                            unlocked: false,
                            isNextVersion: true,
                        }))
                        catalog.value = {
                            ...catalog.value,
                            hasLocalCircleCatalog: true,
                            circleSongs: d.songs ?? [],
                            circleAreas: (d.areas ?? []).map((a: { id: number; name: string; jpName?: string; icon?: string }) => ({
                                id: a.id,
                                name: a.name,
                                jpName: a.jpName,
                                iconUrl: a.icon,
                            })),
                            trophies: d.trophies ?? [],
                            frames: (d.frames ?? []).map((f: { id: number; name: string; image: string }) => ({
                                id: f.id,
                                name: f.name,
                                imageUrl: f.image,
                            })),
                            icons: (d.icons ?? []).map((ic: { id: number; name: string; image: string }) => ({
                                id: ic.id,
                                name: ic.name,
                                imageUrl: ic.image,
                            })),
                            allPlates: [...basePlates, ...extraPlates],
                        }
                    }
                } catch {}
            })
    )

    if (initialQueryToken) {
        // Immediately strip ?token= from address bar and exchange for HttpOnly session cookie
        stripTokenFromAddressBar()
        tasks.push(
            axios.post<YearSummarySessionPayload>(
                `${host}/MaiMaiYearSummary/ExchangeSession`,
                {token: initialQueryToken},
                {withCredentials: true},
            )
                .then(res => {
                    if (!res.data) return
                    applySessionPayload(res.data)
                })
                .catch(err => {
                    const msg = axios.isAxiosError(err) && err.response?.data?.message
                        ? err.response.data.message
                        : '编辑会话已过期，已切换为在线填表模式。'
                    bannerNotice.value = {tone: 'err', text: msg}
                    hasSession.value = false
                    profileDetailsOpen.value = true
                })
        )
    } else if (!isDemoMode) {
        // Attempt to resume HttpOnly cookie session seamlessly (e.g. after page reload)
        tasks.push(
            axios.get<YearSummarySessionPayload>(`${host}/MaiMaiYearSummary/Session`, {withCredentials: true})
                .then(res => {
                    if (res.data?.draft) {
                        applySessionPayload(res.data)
                    } else {
                        hasSession.value = false
                        songPickerSource.value = 'all'
                    }
                })
                .catch(() => {
                    hasSession.value = false
                    songPickerSource.value = 'all'
                })
        )
    }

    await Promise.all(tasks)

    if (!isDemoMode) {
        const savedLocal = readLocalDraft()
        if (savedLocal) {
            if (!hasSession.value) {
                draft.value = savedLocal
                bannerNotice.value = {tone: 'info', text: '已自动恢复本机上次未完成的草稿。'}
            } else if (JSON.stringify(savedLocal) !== JSON.stringify(draft.value)) {
                pendingLocalDraft.value = savedLocal
            }
        }
    }

    initialLoadDone.value = true
    await nextTick()
    measureStage()
}

function isTextInputElement(el: EventTarget | null): boolean {
    if (!(el instanceof HTMLElement)) return false
    const tag = el.tagName.toLowerCase()
    if (tag === 'textarea') return true
    if (tag === 'input') {
        const type = ((el as HTMLInputElement).type || 'text').toLowerCase()
        return !['button', 'submit', 'reset', 'checkbox', 'radio'].includes(type)
    }
    return false
}

function onFocusIn(ev: FocusEvent) {
    if (!isMobileViewport.value || !isTextInputElement(ev.target)) return
    if (keyboardBlurTimer) {
        clearTimeout(keyboardBlurTimer)
        keyboardBlurTimer = null
    }
    isKeyboardOpen.value = true
}

function onFocusOut(ev: FocusEvent) {
    if (!isTextInputElement(ev.target)) return
    if (keyboardBlurTimer) clearTimeout(keyboardBlurTimer)
    keyboardBlurTimer = setTimeout(() => {
        if (!isTextInputElement(document.activeElement)) {
            isKeyboardOpen.value = false
        }
        keyboardBlurTimer = null
    }, 120)
}

let resizeObserver: ResizeObserver | null = null
let addedViewportMeta: HTMLMetaElement | null = null
let previousHtmlLang = ''

function onWindowResize() {
    const mobile = window.innerWidth < 1024
    isMobileViewport.value = mobile
    if (!mobile && activeStep.value === 'preview') {
        activeStep.value = lastEditStep.value || 'profile'
    }
    if (!mobile) {
        isKeyboardOpen.value = false
    }
    nextTick(measureStage)
}

function measureStage() {
    if (stageRef.value) {
        const deduct = isMobileViewport.value ? 20 : 48
        const avail = Math.max(stageRef.value.clientWidth - deduct, 280)
        posterScale.value = Math.min(1, avail / 1080)
    }
    if (posterBoxRef.value) {
        posterNaturalHeight.value = Math.max(posterBoxRef.value.offsetHeight, 900)
    }
}

watch(draft, () => {
    scheduleLocalDraftSave()
    nextTick(measureStage)
}, {deep: true})

watch(showPosterPreview, () => {
    nextTick(measureStage)
})

onMounted(() => {
    previousHtmlLang = document.documentElement.lang
    document.documentElement.lang = 'zh-CN'
    document.documentElement.classList.add('ys-editor-html')
    document.body.classList.add('ys-editor-body')
    if (!document.querySelector('meta[name="viewport"]')) {
        addedViewportMeta = document.createElement('meta')
        addedViewportMeta.name = 'viewport'
        addedViewportMeta.content = 'width=device-width, initial-scale=1.0, viewport-fit=cover'
        document.head.appendChild(addedViewportMeta)
    }
    document.title = '舞萌DX 2026 版本总结 · MarisaBot'

    window.addEventListener('resize', onWindowResize)
    document.addEventListener('focusin', onFocusIn)
    document.addEventListener('focusout', onFocusOut)
    resizeObserver = new ResizeObserver(measureStage)
    if (stageRef.value) resizeObserver.observe(stageRef.value)
    if (posterBoxRef.value) resizeObserver.observe(posterBoxRef.value)

    loadInitialData()
})

onUnmounted(() => {
    document.documentElement.lang = previousHtmlLang
    document.documentElement.classList.remove('ys-editor-html')
    document.body.classList.remove('ys-editor-body')
    window.removeEventListener('resize', onWindowResize)
    document.removeEventListener('focusin', onFocusIn)
    document.removeEventListener('focusout', onFocusOut)
    if (keyboardBlurTimer) clearTimeout(keyboardBlurTimer)
    if (pickToastTimer) clearTimeout(pickToastTimer)
    if (localDraftSaveTimer) clearTimeout(localDraftSaveTimer)
    if (addedViewportMeta) {
        addedViewportMeta.remove()
        addedViewportMeta = null
    }
    resizeObserver?.disconnect()
    closeExportModal()
})
</script>

<style>
html.ys-editor-html,
body.ys-editor-body {
    width: 100% !important;
    min-height: 100vh !important;
    min-height: 100dvh !important;
    margin: 0;
    padding: 0;
    background: #eef2f9;
    overflow-x: hidden;
}
</style>

<style scoped>
.ys-studio {
    --ink: #111629;
    --ink-2: #424b66;
    --ink-3: #64708f;
    --rule: rgba(17, 22, 41, 0.11);
    --accent: #1e5ce6;
    --accent-hover: #1749ba;
    --ok: #15803d;
    --ok-bg: #ecfdf3;
    --surface: #ffffff;
    min-height: 100vh;
    min-height: 100dvh;
    width: 100%;
    display: flex;
    flex-direction: column;
    background: #eef2f9;
    color: var(--ink);
    font-family: 'PingFang SC', 'Torus', 'Hiragino Sans GB', 'Microsoft YaHei', 'Noto Sans SC', sans-serif;
}

.ys-topbar {
    position: sticky;
    top: 0;
    z-index: 30;
    height: 58px;
    padding: 0 24px;
    background: rgba(255, 255, 255, 0.94);
    backdrop-filter: blur(12px);
    border-bottom: 1px solid var(--rule);
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 14px;
}

.ys-brand {
    display: flex;
    align-items: center;
    gap: 10px;
    min-width: 0;
}

.ys-brand-ring {
    width: 24px;
    height: 24px;
    flex-shrink: 0;
}

.ys-studio :is(button, a, input, select, textarea):focus-visible {
    outline: 2px solid var(--accent);
    outline-offset: 2px;
}

@media (prefers-reduced-motion: reduce) {
    .ys-studio *,
    .ys-studio *::before,
    .ys-studio *::after {
        transition-duration: 0.01ms !important;
        animation-duration: 0.01ms !important;
    }
}

.ys-brand-title {
    font-size: 18px;
    font-weight: 700;
    color: var(--ink);
    white-space: nowrap;
}

.ys-brand-title.is-short {
    display: none;
}

.ys-sync-dot {
    width: 8px;
    height: 8px;
    border-radius: 50%;
    flex-shrink: 0;
    background: #94a3b8;
}

.ys-sync-dot.is-ok { background: #16a34a; }
.ys-sync-dot.is-info { background: var(--accent); }
.ys-sync-dot.is-muted { background: #94a3b8; }

.ys-brand-status {
    font-size: 13px;
    font-weight: 700;
    color: var(--ink-2);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-topbar-actions {
    display: flex;
    align-items: center;
    gap: 10px;
    flex-shrink: 0;
}

/* Mobile 5-step progress strip */
.ys-mobile-stepper {
    position: sticky;
    top: 52px;
    z-index: 28;
    display: grid;
    grid-template-columns: repeat(5, minmax(0, 1fr));
    background: #ffffff;
    border-bottom: 1px solid var(--rule);
    padding: 0 4px;
}

.ys-step-pill {
    border: none;
    background: transparent;
    padding: 10px 2px;
    display: flex;
    align-items: center;
    justify-content: center;
    gap: 4px;
    font-size: 12px;
    font-weight: 700;
    color: var(--ink-2);
    border-bottom: 2.5px solid transparent;
    cursor: pointer;
    white-space: nowrap;
    min-width: 0;
    transition: color 140ms ease-out, border-color 140ms ease-out;
}

.ys-step-pill.is-on {
    color: var(--accent);
    border-bottom-color: var(--accent);
}

.ys-step-dot {
    width: 7px;
    height: 7px;
    border-radius: 50%;
    border: 1.5px solid #9aa5be;
    background: transparent;
    box-sizing: border-box;
    flex-shrink: 0;
}

.ys-step-pill.is-done .ys-step-dot,
.ys-tab.is-done .ys-step-dot {
    border-color: #16a34a;
    background: #16a34a;
}

.ys-step-pill.is-on .ys-step-dot,
.ys-tab.is-on .ys-step-dot {
    border-color: var(--accent);
    background: var(--accent);
}

.ys-step-text {
    overflow: hidden;
    text-overflow: ellipsis;
}

/* Buttons */
.ys-btn-primary {
    border: none;
    background: #111629;
    color: #fff;
    font-size: 14px;
    font-weight: 700;
    padding: 9px 18px;
    border-radius: 9px;
    cursor: pointer;
    text-decoration: none;
    text-align: center;
    transition: background-color 150ms ease-out, opacity 150ms ease-out;
}

.ys-btn-primary:hover { background: #222b4a; }
.ys-btn-primary:disabled { opacity: 0.55; cursor: not-allowed; }

.ys-btn-accent {
    border: none;
    background: var(--accent);
    color: #fff;
    font-size: 14px;
    font-weight: 700;
    padding: 9px 16px;
    border-radius: 9px;
    cursor: pointer;
    text-decoration: none;
    text-align: center;
    flex-shrink: 0;
    transition: background-color 150ms ease-out, opacity 150ms ease-out;
}

.ys-btn-accent:hover { background: var(--accent-hover); }
.ys-btn-accent:disabled { opacity: 0.55; cursor: not-allowed; }

.ys-btn-ghost {
    border: 1px solid var(--rule);
    background: #fff;
    color: var(--ink);
    font-size: 14px;
    font-weight: 700;
    padding: 8px 14px;
    border-radius: 9px;
    cursor: pointer;
    transition: border-color 150ms ease-out, background-color 150ms ease-out;
}

.ys-btn-ghost:hover { border-color: var(--ink-2); }
.ys-btn-ghost:disabled { opacity: 0.4; cursor: not-allowed; }

.ys-btn-subtle {
    border: 1px solid var(--rule);
    background: #f5f7fc;
    color: var(--ink);
    font-size: 13px;
    font-weight: 700;
    padding: 8px 14px;
    border-radius: 8px;
    cursor: pointer;
    flex-shrink: 0;
}

.ys-notice {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 14px;
    padding: 10px 20px;
    font-size: 14px;
    font-weight: 700;
    border-bottom: 1px solid var(--rule);
}

.ys-notice.is-ok { background: #eaf7f0; color: #165e3a; }
.ys-notice.is-err { background: #fdeeee; color: #9c2432; }
.ys-notice.is-info { background: #ebf3fe; color: #1d4da3; }

.ys-notice-close {
    border: none;
    background: transparent;
    color: inherit;
    font-size: 13px;
    font-weight: 700;
    cursor: pointer;
    flex-shrink: 0;
}

/* Workspace Layout */
.ys-workspace {
    flex: 1;
    display: grid;
    grid-template-columns: minmax(0, 1fr) 432px;
    align-items: start;
}

.ys-stage {
    padding: 20px 24px 48px;
    display: flex;
    flex-direction: column;
    align-items: center;
    min-width: 0;
}

.ys-stage-banner {
    width: 100%;
    max-width: 780px;
    text-align: center;
    margin-bottom: 12px;
    display: flex;
    flex-direction: column;
    gap: 4px;
}

.ys-stage-hint {
    font-size: 13px;
    font-weight: 700;
    color: var(--ink);
}

.ys-stage-subhint {
    font-size: 12px;
    color: var(--ink-2);
}

.ys-stage-viewport {
    position: relative;
    overflow: hidden;
    border-radius: 10px;
    box-shadow: 0 24px 60px -24px rgba(17, 22, 41, 0.28), 0 0 0 1px rgba(17, 22, 41, 0.08);
}

.ys-stage-scaler {
    width: 1080px;
}

/* Right Inspector (PC) */
.ys-inspector {
    position: sticky;
    top: 58px;
    height: calc(100vh - 58px);
    height: calc(100dvh - 58px);
    background: var(--surface);
    border-left: 1px solid var(--rule);
    display: flex;
    flex-direction: column;
    min-width: 0;
}

.ys-tabs {
    display: grid;
    grid-template-columns: repeat(4, minmax(0, 1fr));
    border-bottom: 1px solid var(--rule);
    background: #f7f9fd;
    flex-shrink: 0;
}

.ys-tab {
    border: none;
    background: transparent;
    padding: 13px 4px;
    display: flex;
    align-items: center;
    justify-content: center;
    gap: 5px;
    font-size: 13px;
    font-weight: 700;
    color: var(--ink-2);
    cursor: pointer;
    border-bottom: 2.5px solid transparent;
    white-space: nowrap;
    transition: color 140ms ease-out, border-color 140ms ease-out;
}

.ys-tab.is-on {
    color: var(--accent);
    border-bottom-color: var(--accent);
    background: #fff;
}

.ys-panel-body {
    flex: 1;
    overflow-y: auto;
    padding: 18px 20px 28px;
}

.ys-desktop-foot {
    flex-shrink: 0;
    padding: 12px 18px;
    border-top: 1px solid var(--rule);
    background: #ffffff;
    display: flex;
    align-items: center;
    gap: 10px;
}

.ys-foot-grow {
    flex: 1;
}

/* Step Intro & Guidance Elements */
.ys-form-stack {
    display: flex;
    flex-direction: column;
    gap: 18px;
}

.ys-step-intro {
    display: flex;
    flex-direction: column;
    gap: 4px;
}

.ys-step-intro h2 {
    margin: 0;
    font-size: 17px;
    font-weight: 700;
    color: var(--ink);
}

.ys-step-intro p {
    margin: 0;
    font-size: 13px;
    line-height: 1.5;
    color: var(--ink-2);
}

/* Synced Player Summary Card */
.ys-sync-card {
    padding: 13px 14px;
    border-radius: 11px;
    background: #f4f8ff;
    border: 1px solid rgba(30, 92, 230, 0.18);
    display: flex;
    flex-direction: column;
    gap: 10px;
}

.ys-sync-card-top {
    display: flex;
    align-items: center;
    gap: 12px;
    min-width: 0;
}

.ys-sync-avatar {
    width: 48px;
    height: 48px;
    border-radius: 10px;
    overflow: hidden;
    flex-shrink: 0;
    background: #dce6f8;
    display: flex;
    align-items: center;
    justify-content: center;
}

.ys-sync-avatar :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-sync-monogram {
    font-size: 20px;
    font-weight: 700;
    color: var(--accent);
}

.ys-sync-meta {
    flex: 1;
    min-width: 0;
    display: flex;
    flex-direction: column;
    gap: 4px;
}

.ys-sync-name-row {
    display: flex;
    align-items: center;
    gap: 8px;
    flex-wrap: wrap;
}

.ys-sync-name-row strong {
    font-size: 15px;
    font-weight: 700;
    color: var(--ink);
    max-width: 180px;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-sync-badge {
    font-size: 12px;
    font-weight: 700;
    padding: 2px 8px;
    border-radius: 999px;
    flex-shrink: 0;
}

.ys-sync-badge.is-ok {
    background: var(--ok-bg);
    color: var(--ok);
}

.ys-sync-badge.is-info {
    background: #e6efff;
    color: var(--accent);
}

.ys-sync-stats {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 8px;
    font-size: 13px;
    color: var(--ink-2);
    font-variant-numeric: tabular-nums;
}

.ys-sync-stats b {
    color: var(--ink);
}

.ys-sync-curve-tag {
    color: var(--ok);
    font-weight: 700;
}

.ys-sync-tip {
    font-size: 12px;
    line-height: 1.5;
    color: var(--ink-2);
    padding-top: 8px;
    border-top: 1px solid rgba(30, 92, 230, 0.14);
}

.ys-guest-card {
    padding: 14px;
    border-radius: 11px;
    background: #f5f8ff;
    border: 1px solid rgba(30, 92, 230, 0.22);
}

.ys-guest-card.ys-field-group {
    padding-bottom: 14px;
    border-bottom: 1px solid rgba(30, 92, 230, 0.22);
}

/* Quick-Fill Top 4 Card */
.ys-quickfill-card {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
    padding: 12px 14px;
    border-radius: 10px;
    background: #f2f6ff;
    border: 1px solid rgba(30, 92, 230, 0.22);
}

.ys-quickfill-text {
    display: flex;
    flex-direction: column;
    gap: 2px;
    min-width: 0;
}

.ys-quickfill-text strong {
    font-size: 14px;
    font-weight: 700;
    color: var(--ink);
}

.ys-quickfill-text span {
    font-size: 12px;
    line-height: 1.4;
    color: var(--ink-2);
}

.ys-quickfill-btn {
    font-size: 13px;
    padding: 8px 12px;
    white-space: nowrap;
}

.ys-slot-wrap {
    display: flex;
    flex-direction: column;
    gap: 6px;
}

.ys-inline-toast {
    padding: 9px 12px;
    border-radius: 8px;
    background: var(--ok-bg);
    color: var(--ok);
    border: 1px solid rgba(21, 128, 61, 0.2);
    font-size: 13px;
    font-weight: 700;
    line-height: 1.45;
}

/* Collapsible Accordion Cards */
.ys-accordion {
    border: 1px solid var(--rule);
    border-radius: 10px;
    background: #ffffff;
    overflow: hidden;
}

.ys-accordion.is-open {
    border-color: rgba(30, 92, 230, 0.28);
}

.ys-accordion.is-compact {
    background: #f8faff;
}

.ys-accordion-head {
    width: 100%;
    border: none;
    background: transparent;
    padding: 12px 13px;
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
    cursor: pointer;
    text-align: left;
}

.ys-accordion-title-wrap {
    display: flex;
    align-items: center;
    gap: 8px;
    flex-wrap: wrap;
    min-width: 0;
}

.ys-accordion-title {
    font-size: 14px;
    font-weight: 700;
    color: var(--ink);
}

.ys-accordion.is-compact .ys-accordion-title {
    font-size: 13px;
    color: var(--ink-2);
}

.ys-accordion-badge {
    font-size: 12px;
    font-weight: 700;
    padding: 2px 8px;
    border-radius: 999px;
    background: #eef2f9;
    color: var(--ink-2);
    flex-shrink: 0;
}

.ys-accordion-badge.is-filled {
    background: var(--ok-bg);
    color: var(--ok);
}

.ys-chevron {
    font-size: 14px;
    color: var(--ink-2);
    flex-shrink: 0;
    transition: transform 160ms ease-out;
}

.ys-accordion.is-open > .ys-accordion-head .ys-chevron {
    transform: rotate(180deg);
}

.ys-accordion-body {
    padding: 0 13px 14px;
    display: flex;
    flex-direction: column;
    gap: 12px;
    border-top: 1px solid rgba(17, 22, 41, 0.06);
    padding-top: 12px;
}

.ys-subdivider {
    font-size: 13px;
    font-weight: 700;
    color: var(--ink);
    padding-top: 6px;
    border-top: 1px dashed var(--rule);
}

.ys-opt-pill {
    font-size: 12px;
    font-weight: 700;
    color: var(--ink-2);
    background: #eef2f9;
    padding: 2px 8px;
    border-radius: 999px;
}

.ys-delta-chip {
    font-size: 12px;
    font-weight: 700;
    color: var(--accent);
    background: #e9f1ff;
    padding: 2px 9px;
    border-radius: 999px;
    font-variant-numeric: tabular-nums;
}

.ys-char-count {
    font-size: 12px;
    color: var(--ink-3);
    font-variant-numeric: tabular-nums;
}

.ys-destress-hint {
    font-size: 12px;
    line-height: 1.45;
    color: var(--ink-2);
}

.ys-target-ra-wrap {
    display: flex;
    flex-direction: column;
    gap: 8px;
    margin-top: 4px;
}

/* Field Groups & Inputs */
.ys-field-group {
    display: flex;
    flex-direction: column;
    gap: 10px;
    padding-bottom: 16px;
    border-bottom: 1px solid var(--rule);
}

.ys-field-group:last-child {
    border-bottom: none;
    padding-bottom: 0;
}

.ys-selected-card {
    padding: 13px;
    border: 1px solid rgba(30, 92, 230, 0.2);
    border-radius: 10px;
    background: #ffffff;
}

.ys-selected-card.ys-field-group {
    padding-bottom: 13px;
    border-bottom: 1px solid rgba(30, 92, 230, 0.2);
}

.ys-group-title {
    font-size: 14px;
    font-weight: 700;
    color: var(--ink);
}

.ys-field {
    display: flex;
    flex-direction: column;
    gap: 5px;
    font-size: 13px;
    font-weight: 700;
    color: var(--ink-2);
}

.ys-input {
    width: 100%;
    box-sizing: border-box;
    border: 1px solid rgba(17, 22, 41, 0.2);
    border-radius: 8px;
    padding: 9px 11px;
    font-size: 14px;
    color: var(--ink);
    background: #fff;
    font-family: inherit;
}

.ys-input:focus {
    outline: none;
    border-color: var(--accent);
}

.ys-textarea {
    resize: vertical;
    line-height: 1.55;
}

.ys-select-narrow {
    width: 112px;
    flex-shrink: 0;
}

.ys-two-col {
    display: grid;
    grid-template-columns: 1fr 1fr;
    gap: 10px;
}

.ys-inline-row {
    display: flex;
    gap: 8px;
    align-items: center;
}

.ys-segmented {
    display: flex;
    background: #eef2f9;
    padding: 3px;
    border-radius: 8px;
    gap: 2px;
}

.ys-segmented button {
    flex: 1;
    border: none;
    background: transparent;
    padding: 7px 6px;
    border-radius: 6px;
    font-size: 13px;
    font-weight: 700;
    color: var(--ink-2);
    cursor: pointer;
    white-space: nowrap;
}

.ys-segmented button.is-on {
    background: #fff;
    color: var(--ink);
    box-shadow: 0 1px 3px rgba(17, 22, 41, 0.12);
}

.ys-readonly-bar {
    display: flex;
    justify-content: space-between;
    padding: 9px 12px;
    background: #f5f7fc;
    border-radius: 7px;
    font-size: 13px;
    font-weight: 700;
    color: var(--ink);
}

.ys-computed-line {
    font-size: 13px;
    color: var(--ink);
    font-variant-numeric: tabular-nums;
}

/* Hero Cover Presets (WebKit padding-bottom aspect box guardrail) */
.ys-hero-grid {
    display: grid;
    grid-template-columns: 1fr 1fr;
    gap: 10px;
}

.ys-hero-option {
    border: 2px solid transparent;
    background: #f5f7fc;
    border-radius: 8px;
    overflow: hidden;
    padding: 0;
    cursor: pointer;
    text-align: left;
}

.ys-hero-option.is-on {
    border-color: var(--accent);
}

.ys-hero-thumb {
    position: relative;
    width: 100%;
    height: 0;
    padding-bottom: 43.5%;
    overflow: hidden;
    background: #e4eaf5;
}

.ys-hero-thumb :deep(img) {
    position: absolute;
    inset: 0;
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-hero-option span {
    display: block;
    padding: 6px 8px;
    font-size: 12px;
    font-weight: 700;
    color: var(--ink);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

/* Selected Song Header */
.ys-selected-song-head {
    display: flex;
    align-items: flex-start;
    justify-content: space-between;
    gap: 10px;
}

.ys-selected-song-meta {
    min-width: 0;
    flex: 1;
}

.ys-selected-song-name {
    font-size: 15px;
    font-weight: 700;
    color: var(--ink);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-selected-song-sub {
    margin-top: 2px;
    font-size: 12px;
    color: var(--ink-2);
    font-variant-numeric: tabular-nums;
}

.ys-link-danger {
    border: none;
    background: transparent;
    color: #c83349;
    font-size: 13px;
    font-weight: 700;
    cursor: pointer;
    flex-shrink: 0;
    padding: 2px 4px;
}

/* Picker Lists & WebKit Scrollable Grids (Guardrails preserved) */
.ys-picker-list {
    display: flex;
    flex-direction: column;
    gap: 8px;
    max-height: 300px;
    overflow-y: auto;
    overflow-x: hidden;
    -webkit-overflow-scrolling: touch;
    padding-right: 4px;
}

.ys-picker-list.is-compact {
    max-height: 230px;
}

.ys-picker-list.is-trophy-list {
    max-height: 280px;
}

.ys-picker-song {
    display: flex;
    align-items: center;
    gap: 10px;
    width: 100%;
    box-sizing: border-box;
    min-width: 0;
    flex-shrink: 0;
    padding: 7px 8px;
    border: 1px solid var(--rule);
    border-radius: 8px;
    background: #fff;
    cursor: pointer;
    text-align: left;
}

.ys-picker-song:hover { border-color: var(--accent); }
.ys-picker-song.is-picked-in-slots { border-color: rgba(30, 92, 230, 0.45); background: #f3f7ff; }

.ys-picked-pill {
    flex-shrink: 0;
    font-size: 11px;
    font-weight: 700;
    padding: 2px 7px;
    border-radius: 999px;
    background: #e6efff;
    color: var(--accent);
}

.ys-picker-cn-song {
    width: 100%;
    box-sizing: border-box;
    min-width: 0;
    flex-shrink: 0;
    padding: 8px;
    border: 1px solid var(--rule);
    border-radius: 8px;
    background: #fff;
    display: flex;
    flex-direction: column;
    gap: 8px;
}

.ys-picker-cn-head {
    display: flex;
    align-items: center;
    gap: 10px;
    min-width: 0;
}

.ys-picker-thumb {
    width: 42px;
    height: 42px;
    border-radius: 6px;
    overflow: hidden;
    flex-shrink: 0;
    background: #eef2f9;
}

.ys-picker-thumb :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-picker-meta {
    flex: 1;
    min-width: 0;
}

.ys-picker-title {
    font-size: 14px;
    font-weight: 700;
    color: var(--ink);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-picker-sub {
    margin-top: 2px;
    font-size: 12px;
    color: var(--ink-2);
    font-variant-numeric: tabular-nums;
}

.ys-diff-pills {
    display: flex;
    flex-wrap: wrap;
    gap: 6px;
}

.ys-diff-pick {
    border: 1px solid var(--dc, #9644dc);
    background: #fff;
    color: var(--ink);
    font-size: 13px;
    font-weight: 700;
    padding: 3px 9px;
    border-radius: 5px;
    cursor: pointer;
}

.ys-diff-pick:hover,
.ys-diff-pick.is-picked {
    background: var(--dc, #9644dc);
    color: #fff;
}

/* Achieved Plates */
.ys-none-plate-btn {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
    width: 100%;
    box-sizing: border-box;
    padding: 10px 12px;
    border: 1.5px solid var(--rule);
    border-radius: 9px;
    background: #fff;
    cursor: pointer;
    text-align: left;
    transition: border-color 150ms ease-out, background-color 150ms ease-out;
}

.ys-none-plate-btn:hover { border-color: rgba(30, 92, 230, 0.5); }
.ys-none-plate-btn.is-on { border-color: var(--accent); background: #edf3ff; }

.ys-none-plate-main {
    display: flex;
    flex-direction: column;
    gap: 2px;
    min-width: 0;
}

.ys-none-plate-main strong {
    font-size: 13px;
    font-weight: 700;
    color: var(--ink);
}

.ys-none-plate-main span {
    font-size: 12px;
    color: var(--ink-2);
}

.ys-none-plate-badge {
    flex-shrink: 0;
    font-style: normal;
    font-size: 12px;
    font-weight: 700;
    padding: 3px 8px;
    border-radius: 999px;
    background: #eef2f9;
    color: var(--ink-2);
}

.ys-none-plate-btn.is-on .ys-none-plate-badge {
    background: var(--accent);
    color: #fff;
}

.ys-group-head-row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
}

.ys-view-toggle {
    display: inline-flex;
    background: #eef2f9;
    padding: 2px;
    border-radius: 7px;
    gap: 2px;
    flex-shrink: 0;
}

.ys-view-toggle button {
    border: none;
    background: transparent;
    padding: 4px 10px;
    border-radius: 5px;
    font-size: 12px;
    font-weight: 700;
    color: var(--ink-2);
    cursor: pointer;
}

.ys-view-toggle button.is-on {
    background: #fff;
    color: var(--ink);
    box-shadow: 0 1px 2px rgba(17, 22, 41, 0.12);
}

.ys-grid-scroll {
    overflow-y: auto;
    overflow-x: hidden;
    -webkit-overflow-scrolling: touch;
    padding-right: 2px;
}

.ys-grid-scroll.is-songs { max-height: 320px; }
.ys-grid-scroll.is-plates { max-height: 400px; }
.ys-grid-scroll.is-compact { max-height: 260px; }

.ys-song-thumb-wrap {
    display: flex;
    flex-direction: column;
    gap: 8px;
}

.ys-song-thumb-grid {
    display: grid;
    grid-template-columns: repeat(3, minmax(0, 1fr));
    grid-auto-rows: max-content;
    align-content: start;
    gap: 8px;
}

.ys-song-tile {
    position: relative;
    border: 1.5px solid var(--rule);
    border-radius: 9px;
    background: #fff;
    overflow: hidden;
    min-width: 0;
    transition: border-color 140ms ease-out;
}

.ys-song-tile:hover { border-color: rgba(30, 92, 230, 0.55); }
.ys-song-tile.is-on { border-color: var(--accent); background: #edf3ff; }

.ys-song-tile-btn {
    display: block;
    width: 100%;
    box-sizing: border-box;
    border: none;
    background: transparent;
    padding: 5px 5px 6px;
    cursor: pointer;
    text-align: left;
}

.ys-song-tile-cover {
    position: relative;
    width: 100%;
    height: 0;
    padding-bottom: 100%;
    border-radius: 6px;
    overflow: hidden;
    background: #eef2f9;
}

.ys-song-tile-cover :deep(img) {
    position: absolute;
    inset: 0;
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-tile-check {
    position: absolute;
    z-index: 2;
    left: 4px;
    top: 4px;
    width: 20px;
    height: 20px;
    border-radius: 50%;
    background: var(--accent);
    color: #fff;
    font-size: 12px;
    font-weight: 700;
    display: flex;
    align-items: center;
    justify-content: center;
    box-shadow: 0 2px 6px rgba(17, 22, 41, 0.35);
}

.ys-tile-badge {
    position: absolute;
    z-index: 2;
    right: 4px;
    bottom: 4px;
    padding: 1px 6px;
    border-radius: 4px;
    font-size: 11px;
    font-weight: 700;
    color: #fff;
    background: rgba(118, 52, 188, 0.92);
    line-height: 1.4;
}

.ys-tile-badge.has-remas {
    background: linear-gradient(135deg, #8b3dd4 0%, #c68ff5 100%);
    box-shadow: 0 1px 4px rgba(0, 0, 0, 0.35);
}

.ys-song-tile-title {
    margin-top: 5px;
    width: 100%;
    font-size: 12px;
    line-height: 1.3;
    font-weight: 700;
    color: var(--ink);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-tile-diff-overlay {
    position: absolute;
    inset: 0;
    z-index: 4;
    background: rgba(16, 21, 38, 0.88);
    backdrop-filter: blur(3px);
    display: flex;
    flex-direction: column;
    align-items: stretch;
    justify-content: center;
    gap: 5px;
    padding: 8px;
}

.ys-overlay-diff {
    border: 1.5px solid transparent;
    border-radius: 6px;
    padding: 5px 4px;
    font-size: 12px;
    font-weight: 700;
    cursor: pointer;
    text-align: center;
}

.ys-overlay-diff.is-mas { background: #9644dc; color: #fff; }
.ys-overlay-diff.is-remas { background: #f5ecff; color: #5f2798; border-color: #c79bf4; }
.ys-overlay-diff.is-picked { box-shadow: 0 0 0 2px #fff; }

.ys-overlay-cancel {
    border: none;
    background: transparent;
    color: rgba(255, 255, 255, 0.82);
    font-size: 11px;
    font-weight: 700;
    padding: 2px;
    cursor: pointer;
}

.ys-picker-wish-row {
    display: flex;
    align-items: center;
    gap: 10px;
    width: 100%;
    box-sizing: border-box;
    min-width: 0;
    flex-shrink: 0;
    padding: 7px 8px;
    border: 1px solid var(--rule);
    border-radius: 8px;
    background: #fff;
}

.ys-picker-wish-row.is-on { border-color: var(--accent); background: #edf3ff; }

.ys-wish-diff-btns {
    display: flex;
    align-items: center;
    gap: 5px;
    flex-shrink: 0;
}

.ys-selected-chips {
    display: flex;
    flex-wrap: wrap;
    gap: 6px;
}

.ys-order-chip {
    display: inline-flex;
    align-items: center;
    gap: 4px;
    padding: 4px 8px;
    background: #eef2fa;
    border-radius: 6px;
    font-size: 13px;
    font-weight: 700;
    color: var(--ink);
}

.ys-order-chip button {
    border: none;
    background: transparent;
    color: var(--ink-2);
    cursor: pointer;
    font-size: 14px;
    padding: 0 2px;
}

.ys-order-chip button.is-remove,
.ys-row-actions button.is-remove { color: #c83349; }

.ys-plate-picker-grid {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    grid-auto-rows: max-content;
    align-content: start;
    gap: 8px;
}

.ys-plate-pick {
    display: block;
    width: 100%;
    box-sizing: border-box;
    border: 1.5px solid var(--rule);
    border-radius: 7px;
    padding: 5px;
    background: #fff;
    cursor: pointer;
    text-align: left;
}

.ys-plate-pick.is-unlocked { background: #f5f9ff; }
.ys-plate-pick.is-on { border-color: var(--accent); background: #eaf1ff; }

.ys-plate-pick-img {
    position: relative;
    width: 100%;
    height: 0;
    padding-bottom: 16.111%;
    border-radius: 4px;
    overflow: hidden;
    background: #eef2f9;
}

.ys-plate-pick-img img {
    position: absolute;
    inset: 0;
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-plate-pick-meta {
    margin-top: 4px;
    display: flex;
    justify-content: space-between;
    font-size: 13px;
    font-weight: 700;
    color: var(--ink);
}

.ys-plate-pick-meta small {
    color: var(--accent);
    font-size: 12px;
}

.ys-selected-rows {
    display: flex;
    flex-direction: column;
    gap: 6px;
}

.ys-selected-row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
    padding: 7px 10px;
    background: #f5f7fc;
    border-radius: 7px;
    font-size: 13px;
    font-weight: 700;
    color: var(--ink);
}

.ys-row-actions {
    display: flex;
    gap: 4px;
    flex-shrink: 0;
}

.ys-row-actions button {
    border: none;
    background: #fff;
    border-radius: 4px;
    padding: 2px 6px;
    cursor: pointer;
    font-size: 13px;
}

.ys-area-grid {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    grid-auto-rows: max-content;
    align-content: start;
    gap: 7px;
}

.ys-area-pick {
    border: 1px solid var(--rule);
    background: #fff;
    border-radius: 7px;
    padding: 7px 8px;
    text-align: left;
    cursor: pointer;
    display: flex;
    align-items: center;
    gap: 8px;
    min-width: 0;
    font-size: 13px;
    font-weight: 700;
    color: var(--ink);
}

.ys-area-pick-icon {
    width: 34px;
    height: 34px;
    border-radius: 50%;
    object-fit: cover;
    flex-shrink: 0;
}

.ys-area-pick-text {
    min-width: 0;
    display: flex;
    flex-direction: column;
    gap: 1px;
}

.ys-area-pick-text span {
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-area-pick-text small {
    font-size: 12px;
    font-weight: 400;
    color: var(--ink-3);
}

.ys-area-pick.is-on { border-color: var(--accent); background: #edf3ff; }

.ys-collection-box {
    display: flex;
    flex-direction: column;
    gap: 8px;
}

.ys-color-filter-row {
    display: flex;
    flex-wrap: wrap;
    gap: 6px;
}

.ys-color-chip {
    display: inline-flex;
    align-items: center;
    gap: 5px;
    padding: 4px 10px;
    border: 1px solid var(--rule);
    border-radius: 999px;
    background: #fff;
    color: var(--ink-2);
    font-size: 12px;
    font-weight: 700;
    cursor: pointer;
}

.ys-color-chip:hover { border-color: rgba(30, 92, 230, 0.45); color: var(--ink); }
.ys-color-chip.is-on { border-color: var(--accent); background: #eaf1ff; color: var(--accent); }

.ys-color-dot {
    width: 9px;
    height: 9px;
    border-radius: 50%;
    flex-shrink: 0;
}

.ys-color-dot.is-rainbow { background: conic-gradient(#ff6495, #ffb84d, #4cd97b, #4aa8ff, #a970ff, #ff6495); }
.ys-color-dot.is-gold { background: linear-gradient(135deg, #ffe066, #d99b00); }
.ys-color-dot.is-silver { background: linear-gradient(135deg, #e5edf8, #94a3b8); }
.ys-color-dot.is-bronze { background: linear-gradient(135deg, #e0a370, #9a5b2c); }
.ys-color-dot.is-normal { background: #cbd5e1; border: 1px solid #94a3b8; box-sizing: border-box; }

.ys-selected-trophy {
    display: flex;
    align-items: center;
    gap: 10px;
    padding: 8px 10px;
    background: #f5f7fc;
    border-radius: 8px;
}

.ys-picker-count {
    font-size: 12px;
    font-weight: 700;
    color: var(--ink-3);
}

.ys-picker-trophy-row {
    display: flex;
    flex-direction: column;
    gap: 5px;
    width: 100%;
    box-sizing: border-box;
    min-width: 0;
    flex-shrink: 0;
    padding: 8px 9px;
    border: 1px solid var(--rule);
    border-radius: 8px;
    background: #fff;
    cursor: pointer;
    text-align: left;
}

.ys-picker-trophy-row:hover { border-color: rgba(30, 92, 230, 0.55); }
.ys-picker-trophy-row.is-on { border-color: var(--accent); background: #edf3ff; }

.ys-trophy-row-meta {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
    min-width: 0;
    padding: 0 2px;
}

.ys-trophy-row-desc {
    flex: 1;
    min-width: 0;
    font-size: 12px;
    color: var(--ink-2);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-circle-tag {
    flex-shrink: 0;
    font-style: normal;
    font-size: 11px;
    font-weight: 700;
    color: var(--accent);
    background: rgba(30, 92, 230, 0.1);
    padding: 1px 6px;
    border-radius: 4px;
}

.ys-picker-asset-row {
    display: flex;
    align-items: center;
    gap: 10px;
    width: 100%;
    box-sizing: border-box;
    min-width: 0;
    flex-shrink: 0;
    padding: 6px 8px;
    border: 1px solid var(--rule);
    border-radius: 7px;
    background: #fff;
    cursor: pointer;
    font-size: 13px;
    font-weight: 700;
    color: var(--ink);
    text-align: left;
}

.ys-picker-asset-row:hover { border-color: rgba(30, 92, 230, 0.55); }
.ys-picker-asset-row.is-on { border-color: var(--accent); background: #edf3ff; }

.ys-picker-asset-name {
    flex: 1;
    min-width: 0;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-asset-frame-thumb {
    width: 96px;
    height: 41px;
    border-radius: 4px;
    overflow: hidden;
    flex-shrink: 0;
    background: #e8edf6;
}

.ys-asset-frame-thumb :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-icon-picker-grid {
    display: grid;
    grid-template-columns: repeat(3, minmax(0, 1fr));
    grid-auto-rows: max-content;
    align-content: start;
    gap: 8px;
}

.ys-icon-pick {
    border: 1px solid var(--rule);
    border-radius: 7px;
    padding: 6px;
    background: #fff;
    cursor: pointer;
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 4px;
    min-width: 0;
}

.ys-icon-pick:hover { border-color: rgba(30, 92, 230, 0.55); }
.ys-icon-pick.is-on { border-color: var(--accent); background: #edf3ff; }

.ys-icon-thumb {
    width: 56px;
    height: 56px;
    border-radius: 8px;
    overflow: hidden;
    flex-shrink: 0;
    background: #e8edf6;
}

.ys-icon-thumb :deep(img) {
    width: 100%;
    height: 100%;
    object-fit: cover;
    display: block;
}

.ys-icon-pick span {
    font-size: 12px;
    font-weight: 700;
    color: var(--ink);
    max-width: 100%;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.ys-load-more {
    width: 100%;
    flex-shrink: 0;
    padding: 8px 10px;
    border: 1px dashed rgba(17, 22, 41, 0.22);
    border-radius: 7px;
    background: #f8faff;
    color: var(--ink-2);
    font-size: 12px;
    font-weight: 700;
    cursor: pointer;
    text-align: center;
}

.ys-load-more:hover { border-color: var(--accent); color: var(--accent); }

.ys-empty-hint {
    font-size: 13px;
    color: var(--ink-3);
    padding: 6px 0;
}

/* Mobile Fixed Single-Row Bottom Wizard Dock */
.ys-mobile-dock {
    position: fixed;
    left: 0;
    right: 0;
    bottom: 0;
    z-index: 35;
    display: flex;
    align-items: center;
    gap: 10px;
    min-height: 56px;
    box-sizing: border-box;
    padding: 10px 14px calc(10px + env(safe-area-inset-bottom));
    background: rgba(255, 255, 255, 0.96);
    backdrop-filter: blur(12px);
    border-top: 1px solid var(--rule);
    box-shadow: 0 -8px 24px -12px rgba(17, 22, 41, 0.16);
}

.ys-dock-back {
    width: 44px;
    height: 44px;
    padding: 0;
    font-size: 22px;
    line-height: 1;
    flex-shrink: 0;
    display: flex;
    align-items: center;
    justify-content: center;
}

.ys-dock-side {
    height: 44px;
    padding: 0 14px;
    flex-shrink: 0;
    white-space: nowrap;
}

.ys-dock-main {
    flex: 1;
    height: 44px;
    padding: 0 14px;
    font-size: 15px;
    display: flex;
    align-items: center;
    justify-content: center;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

/* Modal */
.ys-modal-backdrop {
    position: fixed;
    inset: 0;
    z-index: 60;
    background: rgba(16, 20, 36, 0.68);
    display: flex;
    align-items: center;
    justify-content: center;
    padding: 16px;
}

.ys-modal {
    width: min(640px, 100%);
    max-height: 90vh;
    max-height: 90dvh;
    background: #fff;
    border-radius: 14px;
    padding: 18px 20px;
    display: flex;
    flex-direction: column;
    gap: 12px;
}

.ys-modal-head {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
}

.ys-modal-head h3 {
    margin: 0;
    font-size: 18px;
    font-weight: 700;
}

.ys-modal-banner {
    padding: 10px 12px;
    border-radius: 8px;
    font-size: 13px;
    font-weight: 700;
    line-height: 1.5;
}

.ys-modal-banner.is-ok {
    background: var(--ok-bg);
    color: var(--ok);
}

.ys-modal-banner.is-info {
    background: #ebf3fe;
    color: #1d4da3;
}

.ys-modal-preview {
    flex: 1;
    overflow-y: auto;
    -webkit-overflow-scrolling: touch;
    border: 1px solid var(--rule);
    border-radius: 8px;
    background: #f5f7fc;
    padding: 8px;
}

.ys-modal-preview img {
    width: 100%;
    height: auto;
    display: block;
    border-radius: 4px;
}

.ys-modal-foot {
    display: flex;
    justify-content: flex-end;
    gap: 10px;
}

.ys-modal-full-btn {
    width: 100%;
    height: 44px;
}

/* Mobile Responsive Overrides (<1024px) */
@media (max-width: 1023px) {
    .ys-studio button {
        touch-action: manipulation;
    }

    .ys-topbar {
        height: 52px;
        padding: 0 12px;
        gap: 8px;
    }

    .ys-brand {
        gap: 7px;
    }

    .ys-brand-status {
        display: none;
    }

    .ys-brand-title.is-full {
        display: none;
    }

    .ys-brand-title.is-short {
        display: inline;
        font-size: 16px;
    }

    .ys-mobile-top-btn {
        padding: 6px 11px;
        font-size: 13px;
    }

    .ys-tabs {
        display: none;
    }

    .ys-workspace {
        grid-template-columns: 1fr;
    }

    .ys-inspector {
        position: static;
        height: auto;
        border-left: none;
        background: #f4f6fb;
    }

    .ys-panel-body {
        padding: 14px 14px 28px;
    }

    .ys-studio.has-mobile-dock .ys-panel-body {
        padding-bottom: calc(92px + env(safe-area-inset-bottom));
    }

    .ys-stage {
        padding: 12px 10px 28px;
    }

    .ys-studio.has-mobile-dock .ys-stage {
        padding-bottom: calc(92px + env(safe-area-inset-bottom));
    }

    /* Prevent iOS Safari auto-zoom on focus (must be >= 16px) */
    .ys-input {
        font-size: 16px;
        padding: 10px 12px;
    }

    .ys-select-narrow {
        width: 102px;
    }

    .ys-quickfill-card {
        flex-direction: column;
        align-items: stretch;
    }

    .ys-quickfill-btn {
        width: 100%;
        padding: 10px 12px;
        font-size: 14px;
    }

    .ys-modal {
        padding: 14px 14px calc(14px + env(safe-area-inset-bottom));
    }

    .is-hidden-mobile {
        display: none !important;
    }
}
</style>
