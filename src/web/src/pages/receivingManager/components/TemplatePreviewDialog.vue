<template>
  <q-dialog ref="dialogRef" @hide="onDialogHide">
    <q-card class="template-preview">
      <TitleBar :title="t('pages.receivingManagement.previewNamedTemplate', { name: template.name })"
        @close="onDialogCancel" />
      <div class="q-pa-sm">
        <iframe v-if="html !== undefined" class="template-preview__body" sandbox=""
          :title="t('pages.receivingManagement.templatePreview')" :srcdoc="previewDocument" />
        <div v-else-if="isFailed" class="row items-center q-gutter-sm" role="status">
          <span>{{ t('pages.receivingManagement.templatePreviewFailed') }}</span>
          <CommonBtn flat icon="refresh" :label="t('global.retry')" @click="onLoadPreview" />
        </div>
        <div v-else class="row justify-center q-pa-lg">
          <q-spinner color="primary" size="2em" />
        </div>
      </div>
    </q-card>
  </q-dialog>
</template>

<script setup lang="ts">
import { useDialogPluginComponent } from 'quasar'
import TitleBar from 'src/components/windowLike/TitleBar.vue'
import { t } from 'src/i18n/helpers'
import { loadInboxTemplate, type InboxTemplateContext, type InboxTemplateOption } from './inboxTemplateApi'
import { renderInboxTemplate, resolveInboxTemplateValues } from './renderInboxTemplate'

const { template, context, renderedHtml } = defineProps<{
  template: InboxTemplateOption
  context: InboxTemplateContext
  renderedHtml?: string
}>()
defineEmits([...useDialogPluginComponent.emits])
const { dialogRef, onDialogHide, onDialogCancel } = useDialogPluginComponent()
const html = ref(renderedHtml)
const isFailed = ref(false)
const controller = new AbortController()
const previewPolicy = `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data: http: https:; style-src 'unsafe-inline'">`
const previewDocument = computed(() => previewPolicy + (html.value ?? ''))

async function onLoadPreview() {
  isFailed.value = false
  try {
    const { data } = await loadInboxTemplate(template.id, context, undefined, controller.signal)
    if (!controller.signal.aborted) html.value = renderInboxTemplate(data.content, resolveInboxTemplateValues(data, context))
  } catch {
    if (!controller.signal.aborted) isFailed.value = true
  }
}

onMounted(() => {
  if (renderedHtml === undefined) void onLoadPreview()
})
onBeforeUnmount(() => controller.abort())
</script>

<style lang="scss" scoped>
.template-preview {
  width: 720px;
  max-width: 95vw;
}

.template-preview__body {
  display: block;
  width: 100%;
  height: min(55vh, 480px);
  border: none;
  outline: none;
}
</style>
