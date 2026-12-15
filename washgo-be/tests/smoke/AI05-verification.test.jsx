import { act, fireEvent, render, screen } from '@testing-library/react'
import { beforeEach, expect, it, vi } from 'vitest'
import { MemoryRouter } from 'react-router-dom'
import i18n from '~/i18n'
import { customerChatbotApi as api } from '~/apis/customer/customerChatbotApi'
import { CHATBOT_CONFIG as CONFIG } from '~/utils/config/constants'
import CustomerChatbot from './CustomerChatbot'

vi.mock('react-redux', () => ({
  useSelector: select => select({ auth: { user: { id: 'customer', fullName: 'Test Customer' } } }),
}))
vi.mock('~/apis/customer/customerChatbotApi', async original => ({
  ...await original(),
  customerChatbotApi: { conversations: vi.fn(), messages: vi.fn(), send: vi.fn(), lookup: vi.fn(), remove: vi.fn() },
}))

const button = key => screen.getByRole('button', { name: i18n.t('chatbot.' + key), exact: true })
const turn = (requestId, status) => ({
  conversationId: 'conversation', messageId: 'message', requestId, status, answer: null, cards: [], sources: [],
})
const mount = () => render(<MemoryRouter><CustomerChatbot onOpenTerms={vi.fn()} /></MemoryRouter>)
const open = async () => {
  fireEvent.click(button('open'))
  await screen.findByRole('dialog')
}
const send = async message => {
  fireEvent.change(screen.getByRole('textbox'), { target: { value: message } })
  fireEvent.click(button('send'))
  await act(async () => {})
}

beforeEach(async () => {
  vi.resetAllMocks()
  await i18n.changeLanguage('en')
  window.scrollTo = vi.fn()
  api.conversations.mockResolvedValue({ items: [], hasMore: false, nextCursor: null })
})

it.each([
  ['network disconnect', () => api.send.mockRejectedValue(new TypeError('Failed to fetch')), 'unknown', false],
  ['timeout', () => api.send.mockRejectedValue(Object.assign(new Error('Request timed out'), { code: 'ECONNABORTED' })), 'unknown', false],
  ['HTTP 503', () => api.send.mockImplementation(async (_, payload) => {
    const failed = { ...turn(payload.requestId, CONFIG.FAILED), answer: null, errorCode: 'AiUnavailable' }
    throw { response: { status: 503, data: { data: failed } } }
  }), 'aiUnavailable', true],
  ['HTTP 429', () => api.send.mockRejectedValue({ response: { status: 429 } }), 'quotaError', true],
  ['invalid response', () => api.send.mockResolvedValue({ unexpected: true }), 'unknown', false],
])('AI-05 %s preserves the question, shows an error and does not resubmit', async (name, arrange, errorKey, canEdit) => {
  const message = 'Keep this AI-05 test question'
  arrange()
  mount()
  await open()
  await send(message)
  expect(await screen.findByText(i18n.t('chatbot.' + errorKey))).toBeVisible()
  if (canEdit) {
    fireEvent.click(button('editRetry'))
    expect(screen.getByRole('textbox')).toHaveValue(message)
  } else {
    expect(screen.getByText(message)).toBeVisible()
    expect(button('recoverFirst')).toBeVisible()
  }
  expect(api.send).toHaveBeenCalledTimes(1)
  expect(api.lookup).not.toHaveBeenCalled()
})
