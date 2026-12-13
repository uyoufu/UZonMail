<template>
  <q-dialog ref="dialogRef" @hide="onDialogHide" :persistent='true'>
    <q-card class="inbox-templates">
      <TitleBar :title="t('pages.receivingManagement.insertTemplate')" @close="onDialogCancel" />
      <div class="template-columns q-pa-sm" :class="{ 'template-columns--with-variables': details?.variables.length }">
        <section class="column q-gutter-y-sm template-list">
          <SearchInput v-model="filter" clearable hide-bottom-space
            :placeholder="t('pages.receivingManagement.searchTemplate')"
            :aria-label="t('pages.receivingManagement.searchTemplate')" />
          <q-list class="template-scroll rounded-borders" bordered dense>
            <div v-for="option in templates" :key="option.id" class="row no-wrap items-center q-pr-xs">
              <q-item dense class="col" clickable :active="option.id === selectedId" @click="onSelect(option.id)">
                <q-item-section><q-item-label lines="1">{{ option.name }}</q-item-label></q-item-section>
              </q-item>
              <q-spinner v-if="option.id === selectedId && isLoadingDetails" color="primary" size="24px" />
              <CommonBtn v-else icon="visibility" flat :tooltip="t('pages.receivingManagement.templatePreview')"
                :aria-label="t('pages.receivingManagement.previewNamedTemplate', { name: option.name })"
                @click="onPreview(option)" />
            </div>
            <q-item dense v-if="!isLoadingList && !templates.length"><q-item-section>{{
              t('pages.receivingManagement.noTemplates')
                }}</q-item-section></q-item>
            <CommonBtn v-if="hasMore" flat icon="expand_more" :label="t('pages.receivingManagement.moreTemplates')"
              :loading="isLoadingList" @click="onSearch(true)" />
          </q-list>
        </section>
        <q-card v-if="details?.variables.length" flat bordered class="template-scroll">
          <q-card-section class="q-pa-sm text-subtitle2">
            {{ t('pages.receivingManagement.templateVariables') }}
          </q-card-section>
          <q-card-section class="q-pa-sm q-pt-none column q-gutter-y-sm">
            <q-input v-for="variable in details.variables" :key="variable" :model-value="values.get(variable)" dense
              outlined hide-bottom-space :label="variable" :error="failed.has(variable)"
              @update:model-value="value => onValue(variable, String(value ?? ''))">
              <template v-if="details.values[variable]?.isJavaScript" #append>
                <CommonBtn flat icon="refresh" :loading="refreshing.has(variable)" :tooltip="t('global.retry')"
                  @click="onRefresh(variable)" />
              </template>
            </q-input>
          </q-card-section>
        </q-card>
      </div>
      <q-card-actions align="right">
        <CommonBtn icon="check" :label="t('pages.receivingManagement.applyTemplate')"
          :disable="!details || refreshing.size > 0" @click="onApply" />
      </q-card-actions>
    </q-card>
  </q-dialog>
</template>

<script setup lang="ts">
import { useDialogPluginComponent } from 'quasar'
import SearchInput from 'src/components/searchInput/SearchInput.vue'
import TitleBar from 'src/components/windowLike/TitleBar.vue'
import { t } from 'src/i18n/helpers'
import { loadInboxTemplate, searchInboxTemplates, type InboxTemplateContext, type InboxTemplateDetails, type InboxTemplateOption } from './inboxTemplateApi'
import { renderInboxTemplate, resolveInboxTemplateValues } from './renderInboxTemplate'
import { useInboxTemplatePreview } from './useInboxTemplatePreview'

const { context = {} } = defineProps<{ context?: InboxTemplateContext }>()
defineEmits([...useDialogPluginComponent.emits])
const { dialogRef, onDialogHide, onDialogOK, onDialogCancel } = useDialogPluginComponent()
const filter = ref<string | null | undefined>('')
const templates = ref<InboxTemplateOption[]>([])
const details = ref<InboxTemplateDetails>()
const values = ref(new Map<string, string>())
const failed = ref(new Set<string>())
const refreshing = ref(new Set<string>())
const selectedId = ref<number>()
const isLoadingList = ref(false)
const isLoadingDetails = ref(false)
const hasMore = ref(false)
let searchSequence = 0
let selectionSequence = 0
const rendered = computed(() => details.value ? renderInboxTemplate(details.value.content, values.value) : '')
const selectedPreview = computed(() => details.value && selectedId.value !== undefined
  ? { id: selectedId.value, html: rendered.value } : undefined)
const { onPreview } = useInboxTemplatePreview(context, selectedPreview)

async function onSearch(append = false) {
  const sequence = ++searchSequence
  isLoadingList.value = true
  try {
    const { data } = await searchInboxTemplates(filter.value?.trim() ?? '', append ? templates.value.length : 0)
    if (sequence !== searchSequence) return
    templates.value = append ? [...templates.value, ...data] : data
    hasMore.value = data.length === 25
  } finally {
    if (sequence === searchSequence) isLoadingList.value = false
  }
}

async function onSelect(id: number) {
  if (selectedId.value === id && details.value) return
  const sequence = ++selectionSequence
  selectedId.value = id
  details.value = undefined
  failed.value.clear()
  refreshing.value.clear()
  isLoadingDetails.value = true
  try {
    const { data } = await loadInboxTemplate(id, context)
    if (sequence !== selectionSequence) return
    values.value = resolveInboxTemplateValues(data, context)
    failed.value = new Set(data.variables.filter(name => data.values[name]?.failed))
    details.value = data
  } finally {
    if (sequence === selectionSequence) isLoadingDetails.value = false
  }
}

function onValue(name: string, value: string) {
  values.value.set(name, value)
  failed.value.delete(name)
}

async function onRefresh(name: string) {
  const id = selectedId.value
  const sequence = selectionSequence
  if (!id) return
  const previous = values.value.get(name)
  refreshing.value.add(name)
  try {
    const value = (await loadInboxTemplate(id, context, name)).data.values[name]
    if (sequence !== selectionSequence || values.value.get(name) !== previous) return
    if (value && !value.failed) onValue(name, value.value ?? '')
    else failed.value.add(name)
  } finally {
    if (sequence === selectionSequence) refreshing.value.delete(name)
  }
}

function onApply() {
  if (details.value) onDialogOK(rendered.value)
}

watch(filter, () => void onSearch())
onMounted(() => void onSearch())
</script>

<style lang="scss" scoped>
.inbox-templates {
  width: 850px;
  max-width: 95vw;
}

.template-columns {
  display: grid;
  align-items: start;
  grid-template-columns: minmax(0, 1fr);
  gap: 12px;
}

.template-list .q-item {
  min-width: 0;
}

.template-scroll {
  max-height: 55vh;
  overflow: auto;
}

@media (min-width: 601px) {
  .template-columns--with-variables {
    grid-template-columns: minmax(0, 2fr) minmax(0, 3fr);
  }
}

@media (max-width: 600px) {
  .template-scroll {
    max-height: 29vh;
  }
}
</style>
