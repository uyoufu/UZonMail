import { flushPromises, mount } from '@vue/test-utils'
import { computed, onMounted, ref } from 'vue'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import LicenseManager from 'src/pages/systemSetting/license/LicenseManager.vue'

const mocks = vi.hoisted(() => ({
  updateLicenseInfo: vi.fn(),
  notifyError: vi.fn(),
  confirmOperation: vi.fn()
}))

vi.mock('src/api/pro/license', () => ({
  LicenseType: { Community: 1, Professional: 2 },
  updateLicenseInfo: mocks.updateLicenseInfo,
  getLicenseInfo: vi.fn().mockResolvedValue({ data: { licenseType: 1 } }),
  updateExistingLicenseInfo: vi.fn().mockResolvedValue({ data: { licenseType: 1 } }),
  removeLicense: vi.fn()
}))
vi.mock('src/utils/dialog', () => ({
  notifyError: mocks.notifyError,
  notifySuccess: vi.fn(),
  confirmOperation: mocks.confirmOperation,
  notifyUntil: (action: () => Promise<void>) => action()
}))
vi.mock('src/i18n/helpers', () => ({ t: (key: string) => key }))
vi.mock('src/stores/user', () => ({
  useUserInfoStore: () => ({ hasProPlugin: true, setInstalledPlugins: vi.fn(), setUserLoginInfo: vi.fn() })
}))
vi.mock('src/stores/routes', () => ({ useRoutesStore: () => ({ resetDynamicRoutes: vi.fn() }) }))
vi.mock('src/api/user', () => ({
  userRelogin: vi.fn().mockResolvedValue({ data: { userInfo: {}, token: '', access: [], installedPlugins: [] } })
}))
vi.mock('src/compositions/permission', () => ({ usePermission: () => ({ isSuperAdmin: ref(true) }) }))
vi.mock('src/components/asyncTooltip/AsyncTooltip.vue', () => ({ default: { template: '<span />' } }))

function mountLicense() {
  return mount(LicenseManager, {
    global: {
      stubs: {
        QInput: {
          name: 'LicenseInputStub',
          props: ['modelValue'],
          emits: ['update:modelValue', 'focus', 'keydown'],
          template: `<div><input :value="modelValue" @input="$emit('update:modelValue', $event.target.value)"
            @focus="$emit('focus')" @keydown="$emit('keydown', $event)" /><slot name="append" /></div>`
        },
        QIcon: { props: ['color'], template: '<span class="activation-icon" :data-color="color"><slot /></span>' }
      }
    }
  })
}

beforeEach(() => {
  vi.clearAllMocks()
  vi.stubGlobal('computed', computed)
  vi.stubGlobal('onMounted', onMounted)
  vi.stubGlobal('ref', ref)
  vi.spyOn(window.location, 'reload').mockImplementation(() => {})
  mocks.confirmOperation.mockResolvedValue(true)
  mocks.updateLicenseInfo.mockResolvedValue({ data: { licenseType: 2 } })
})

afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('license activation validation', () => {
  const visibleAscii = Array.from({ length: 94 }, (_, index) => String.fromCharCode(0x21 + index)).join('')

  it.each(['m!~4', 'A'.repeat(43), 'x'.repeat(128), visibleAscii, 'Mixed-Case_Code/2026+!='])(
    'submits the trimmed code with case and punctuation preserved', async (code) => {
      const wrapper = mountLicense()
      await flushPromises()
      const input = wrapper.get('input')
      await input.setValue(` \t${code}\r\n `)
      await input.trigger('focus')
      expect(wrapper.get('.activation-icon').attributes('data-color')).toBe('positive')
      await input.trigger('keydown', { key: 'Enter' })
      await flushPromises()
      expect(mocks.updateLicenseInfo).toHaveBeenCalledExactlyOnceWith(code)
      expect(mocks.notifyError).not.toHaveBeenCalled()
      wrapper.unmount()
    }
  )

  it.each(['', ' \t\n', 'abc', 'x'.repeat(129), 'ab cd', 'ab\tcd', 'ab\ncd', 'abc\0', 'abc\x7f', '中文激活码', 'abc😀'])(
    'rejects invalid input before confirmation or API calls', async (code) => {
      const wrapper = mountLicense()
      await flushPromises()
      const input = wrapper.get('input')
      wrapper.getComponent({ name: 'LicenseInputStub' }).vm.$emit('update:modelValue', code)
      await input.trigger('focus')
      expect(wrapper.get('.activation-icon').attributes('data-color')).toBe('white')
      await input.trigger('keydown', { key: 'Enter' })
      await flushPromises()
      expect(mocks.notifyError).toHaveBeenCalledWith('pages.license.licenseCodeLengthRequirement')
      expect(mocks.confirmOperation).not.toHaveBeenCalled()
      expect(mocks.updateLicenseInfo).not.toHaveBeenCalled()
      wrapper.unmount()
    }
  )
})
