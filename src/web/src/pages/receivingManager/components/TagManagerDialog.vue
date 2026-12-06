<template>
  <q-dialog ref="dialogRef" @hide="onDialogHide">
    <q-card class="inbox-tag-dialog" :class="{ 'is-editing': !!active }">
      <TitleBar :title="t('pages.receivingManagement.tags')" @close="onDialogCancel" />
      <div class="dialog-columns q-pa-sm">
        <section class="column q-gutter-y-sm">
          <div class="text-weight-medium">{{ target.name }}</div>
          <q-select v-model="selected" :options="options" option-label="name" option-value="id"
            multiple use-input hide-selected dense options-dense outlined hide-bottom-space
            :label="t('pages.receivingManagement.tags')" @filter="onFilter" @new-value="onNewTag" />
          <div class="tag-selection">
            <MailTagChip v-for="tag in selected" :key="tag.id" :tag="tag" clickable removable
              :class="{ 'bg-grey-3': activeId === tag.id }" @select="activeId = tag.id" @remove="onRemove(tag.id)" />
          </div>
        </section>
        <section v-if="active" class="column q-gutter-y-sm">
          <q-input v-model="active.name" dense outlined hide-bottom-space maxlength="100" :label="t('pages.receivingManagement.tagName')" />
          <q-select v-model="active.icon" :options="iconOptions" use-input clearable dense options-dense outlined hide-bottom-space
            :label="t('pages.receivingManagement.tagIcon')" @filter="onFilterIcon">
            <template #option="scope">
              <q-item v-bind="scope.itemProps">
                <q-item-section avatar><q-icon :name="getMaterialIcon(scope.opt)" /></q-item-section>
                <q-item-section>{{ scope.opt }}</q-item-section>
              </q-item>
            </template>
          </q-select>
          <div class="row items-center q-gutter-sm">
            <ColorPicker v-model="active.color" :label="t('pages.receivingManagement.tagColor')" />
            <q-select v-model="active.displayMode" emit-value map-options :options="modes" dense options-dense outlined hide-bottom-space
              class="col" :label="t('pages.receivingManagement.tagDisplayMode')" />
          </div>
        </section>
      </div>
      <q-card-actions align="right">
        <CommonBtn icon="save" :label="t('common.save')" :loading="isSaving" :disable="isLoading" @click="onSave" />
      </q-card-actions>
      <q-inner-loading :showing="isLoading" />
    </q-card>
  </q-dialog>
</template>

<script setup lang="ts">
import { useDialogPluginComponent } from 'quasar'
import TitleBar from 'src/components/windowLike/TitleBar.vue'
import ColorPicker from 'src/components/colorPicker/ColorPicker.vue'
import { getMailTags, MailTagDisplayMode, saveCategoryTagSelection, saveContactTagSelection, type IMailTag } from 'src/api/mailConversation'
import { t } from 'src/i18n/helpers'
import MailTagChip from './tags/MailTagChip.vue'
import { getMaterialIcon, materialIcons } from './tags/materialIcons'

const { target } = defineProps<{ target: { id: number, name: string, tags: IMailTag[], isCategory?: boolean } }>()
defineEmits([...useDialogPluginComponent.emits])
const { dialogRef, onDialogHide, onDialogOK, onDialogCancel } = useDialogPluginComponent()
const selected = ref(target.tags.map(tag => ({ ...tag })))
const tags = ref<IMailTag[]>([])
const options = ref<IMailTag[]>([])
const activeId = ref<number>()
const isLoading = ref(true)
const isSaving = ref(false)
const active = computed(() => selected.value.find(tag => tag.id === activeId.value))
const iconOptions = ref(materialIcons)
let nextId = -1
const modes = computed(() => [
  { label: t('pages.receivingManagement.tagModeName'), value: MailTagDisplayMode.Name },
  { label: t('pages.receivingManagement.tagModeIcon'), value: MailTagDisplayMode.Icon },
  { label: t('pages.receivingManagement.tagModeBoth'), value: MailTagDisplayMode.IconAndName }
])

function onFilter(value: string, update: (callback: () => void) => void) {
  update(() => {
    const query = value.trim().toLowerCase()
    options.value = tags.value.filter(tag => tag.name.toLowerCase().includes(query))
      .map(tag => selected.value.find(item => item.id === tag.id) ?? { ...tag })
  })
}

function onFilterIcon(value: string, update: (callback: () => void) => void) {
  update(() => { iconOptions.value = materialIcons.filter(icon => icon.includes(value.trim().toLowerCase())) })
}

function onNewTag(value: string, done: (tag?: IMailTag, mode?: 'add-unique') => void) {
  const name = value.trim()
  if (!name || name.length > 100) return done()
  const existing = [...selected.value, ...tags.value].find(tag => tag.name.toLowerCase() === name.toLowerCase())
  const tag = existing ? { ...existing } : { id: nextId--, name, color: '#1976d2', displayMode: MailTagDisplayMode.Name }
  done(tag, 'add-unique')
  activeId.value = tag.id
}

function onRemove(id: number) {
  selected.value = selected.value.filter(tag => tag.id !== id)
  if (activeId.value === id) activeId.value = undefined
}

async function onSave() {
  isSaving.value = true
  try {
    const saveSelection = target.isCategory ? saveCategoryTagSelection : saveContactTagSelection
    await saveSelection(target.id, selected.value.map(({ id, ...definition }) => {
      const original = tags.value.find(tag => tag.id === id)
      if (!original) return { definition }
      const changed = original.name !== definition.name || original.color !== definition.color
        || original.icon !== definition.icon || original.displayMode !== definition.displayMode
      return changed ? { id, definition } : { id }
    }))
    onDialogOK()
  } finally {
    isSaving.value = false
  }
}

onMounted(async () => {
  try {
    tags.value = (await getMailTags()).data
  } finally {
    isLoading.value = false
  }
})
</script>

<style scoped lang="scss">
.inbox-tag-dialog {
  width: 400px;
  max-width: 95vw;
}

.dialog-columns {
  display: grid;
  gap: 1rem;
  grid-template-columns: minmax(0, 1fr);
}

@media (width > 600px) {
  .inbox-tag-dialog.is-editing {
    width: 760px;

    .dialog-columns {
      grid-template-columns: repeat(2, minmax(0, 1fr));
    }
  }
}

.tag-selection { max-height: 40vh; overflow: auto; }
</style>
