<template>
  <div class="column unsubscribe-page_container">
    <div v-html="unsubscribeHtml" :inert="true"></div>
    <q-input v-if="requiresEmail && !unsubscribed" v-model.trim="email" type="email" outlined class="q-mt-md" :label="t('unsubscribePage.email')" />
    <CommonBtn class="q-mt-xl self-center" :label="btnLabel" :disable="!token || !ready || submitting || unsubscribed || (requiresEmail && !email)"
      @click="onUnsubscribeClicked" size="md" />
  </div>
</template>

<script lang="ts" setup>
import CommonBtn from 'src/components/buttons/CommonBtn.vue'
import { useI18n } from 'vue-i18n'
import { getCurrentLocale } from 'src/i18n/helpers'
const { t } = useI18n()

const props = defineProps({
  htmlContent: {
    type: String,
    required: false,
    default: ''
  }
})

const token = ref('')
const unsubscribeId = ref(0)

import { useRoute } from 'vue-router'
import { useQuasar } from 'quasar'
import { getUnsubscribePage } from 'src/api/pro/unsubscribePage'
import { getUnsubscribeTarget, isUnsubscribed, unsubscribe } from 'src/api/pro/unsubscribe'

const route = useRoute()
const $q = useQuasar()
async function loadUnsubscribePage () {
  // 若有传递 unsubscribeId, 则请求 unsubscribeId 对应的 html
  if (props.htmlContent) {
    unsubscribeHtml.value = props.htmlContent
    return
  }

  // 获取 token
  token.value = route.query.token as string

  // 获取当前语言，根据语言获取对应的退订页面
  unsubscribeId.value = Number(route.query.unsubscribeId) || 0
  const { data } = await getUnsubscribePage(token.value, unsubscribeId.value, $q.lang.getLocale())
  unsubscribeHtml.value = data.htmlContent

  if (token.value) {
    const target = await getUnsubscribeTarget(token.value)
    requiresEmail.value = target.data.requiresEmail
    ready.value = true
    const { data: isUnsubscribedResult } = await isUnsubscribed(token.value)
    if (isUnsubscribedResult) {
      unsubscribed.value = true
    }
  }
}

onMounted(loadUnsubscribePage)

watch(getCurrentLocale(), async () => {
  if (!props.htmlContent)
    await loadUnsubscribePage()
})

const unsubscribeHtml = ref('<div>empty</div>')
const btnLabel = computed(() => unsubscribed.value
  ? t('unsubscribePage.unsubscribed')
  : t('unsubscribePage.unsubscribe'))
const unsubscribed = ref(false)
const requiresEmail = ref(false)
const email = ref('')
const ready = ref(false)
const submitting = ref(false)
async function onUnsubscribeClicked() {
  if (!token.value || submitting.value) return
  submitting.value = true
  try {
    const { data } = await unsubscribe(token.value, requiresEmail.value ? email.value : undefined)
    unsubscribed.value = data
  } finally {
    submitting.value = false
  }
}
</script>

<style lang="scss" scoped>
.unsubscribe-page_container {
  min-width: 0;
  width: 100%;
  height: 100%;
  padding: 20px;
  overflow: auto;
}
</style>
