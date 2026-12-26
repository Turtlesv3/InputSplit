import { describe, expect, it } from 'vitest'
import { DEFAULT_FEATURES, type Seat, type StartIsolationInput } from '@shared/domain'
import { FakeBackend, sessionStatus } from '../native/__fixtures__/fake-backend'
import { Logger } from './logger'
import { SeatsService } from './seats-service'

function input(
  seat: Seat,
  pid: number,
  slot: number,
  overrides: Partial<StartIsolationInput> = {},
): StartIsolationInput {
  return {
    seat,
    target: {
      pid,
      hwnd: pid,
      title: `Game ${pid}`,
      exeName: `game${pid}.exe`,
      exePath: `C:\\Games\\game${pid}.exe`,
    },
    controllerSlot: slot,
    displayId: null,
    moveWindow: false,
    restoreOnExit: true,
    features: { ...DEFAULT_FEATURES, xinputSlotLock: true },
    ...overrides,
  }
}

function setup(twoPlayers = true) {
  let two = twoPlayers
  const backend = new FakeBackend()
  let nextSession = 7
  backend.handlers.checkTarget = (params) => {
    const { pid } = params as { pid: number }
    return {
      pid,
      exePath: `C:\\Games\\game${pid}.exe`,
      architecture: 'x64',
      blockers: [],
      warnings: [],
      antiCheat: null,
    }
  }
  backend.handlers.startIsolation = (params) => {
    const { pid } = params as { pid: number }
    return sessionStatus({ sessionId: nextSession++, pid })
  }
  backend.handlers.stopIsolation = () => ({})
  const seats = new SeatsService(
    backend,
    new Logger(null),
    () => two,
    undefined,
    () => 100_000,
  )
  return { backend, seats, setTwoPlayers: (value: boolean) => (two = value) }
}

describe('SeatsService', () => {
  it('offers seat 1 only when two players is on', async () => {
    const { seats, setTwoPlayers } = setup(true)
    expect(seats.freeSeat()).toBe(0)
    expect(seats.anyTaken()).toBe(false)
    await seats.start(input(0, 42, 0))
    expect(seats.anyTaken()).toBe(true)
    expect(seats.freeSeat()).toBe(1)
    setTwoPlayers(false)
    expect(seats.freeSeat()).toBeNull()
    setTwoPlayers(true)
    await seats.start(input(1, 43, 1))
    expect(seats.freeSeat()).toBeNull()
    expect(seats.get(0).phase).toBe('running')
    expect(seats.get(1).phase).toBe('running')
  })

  it('refuses seat 1 while two players is off', async () => {
    const { seats, backend } = setup(false)
    await expect(seats.start(input(1, 43, 1))).rejects.toMatchObject({ code: 'forbidden' })
    expect(backend.calls).toHaveLength(0)
  })

  it('keeps two games on separate controller slots', async () => {
    const { seats, backend } = setup(true)
    await seats.start(input(0, 42, 0))
    await seats.start(input(1, 43, 1))
    const starts = backend.calls.filter((c) => c.method === 'startIsolation')
    expect(starts).toHaveLength(2)
    expect(starts.map((c) => (c.params as { xinputSlot: number | null }).xinputSlot)).toEqual([
      0, 1,
    ])
  })

  it('refuses the same game on the other seat', async () => {
    const { seats, backend } = setup(true)
    await seats.start(input(0, 42, 0))
    const view = await seats.start(input(1, 42, 1))
    expect(view.phase).toBe('failed')
    expect(view.error?.code).toBe('sameGame')
    expect(backend.calls.filter((c) => c.method === 'startIsolation')).toHaveLength(1)
  })

  it('refuses the same controller slot for the second player', async () => {
    const { seats, backend } = setup(true)
    await seats.start(input(0, 42, 1))
    const view = await seats.start(input(1, 43, 1))
    expect(view.phase).toBe('failed')
    expect(view.error?.code).toBe('controllerInUse')
    expect(backend.calls.filter((c) => c.method === 'startIsolation')).toHaveLength(1)
  })

  it('refuses two games that would both read every controller', async () => {
    const { seats } = setup(true)
    await seats.start(input(0, 42, 0))
    const shared = await seats.start(
      input(1, 43, 1, { features: { ...DEFAULT_FEATURES, xinputSlotLock: false } }),
    )
    expect(shared.phase).toBe('failed')
    expect(shared.error?.code).toBe('controllerShared')
  })

  it('allows a second game that does not read controllers', async () => {
    const { seats } = setup(true)
    await seats.start(input(0, 42, 0))
    const view = await seats.start(
      input(1, 43, 0, {
        features: { ...DEFAULT_FEATURES, xinputSlotLock: false, xinputBackground: false },
      }),
    )
    expect(view.phase).toBe('running')
  })

  it('finds the seat locked to a controller slot', async () => {
    const { seats } = setup(true)
    expect(seats.seatForSlot(2)).toBeNull()
    await seats.start(input(0, 42, 2))
    expect(seats.seatForSlot(2)).toBe(0)
    expect(seats.seatForSlot(0)).toBeNull()
    expect(seats.seatForSlot(3)).toBeNull()
  })

  it('forwards changes, outcomes and the last start request', async () => {
    const { seats } = setup(true)
    const changes: { seat: Seat; phase: string }[] = []
    const outcomes: { exeName: string; outcome: string }[] = []
    seats.changes.on(({ seat, view }) => changes.push({ seat, phase: view.phase }))
    seats.outcomes.on((o) => outcomes.push(o))
    expect(seats.lastStart()).toBeNull()

    const first = input(0, 42, 0)
    await seats.start(first)
    expect(seats.lastStart()).toBe(first)
    expect(changes.some((c) => c.seat === 0 && c.phase === 'running')).toBe(true)

    const second = input(1, 43, 1)
    await seats.start(second)
    expect(seats.lastStart()).toBe(second)

    await seats.stop(1)
    expect(seats.get(1).phase).toBe('ended')
    expect(outcomes).toEqual([{ exeName: 'game43.exe', outcome: 'works' }])
  })

  it('stops every seat at once', async () => {
    const { seats, backend } = setup(true)
    await seats.start(input(0, 42, 0))
    await seats.start(input(1, 43, 1))
    await seats.stopAll()
    expect(seats.get(0).phase).toBe('ended')
    expect(seats.get(1).phase).toBe('ended')
    expect(backend.calls.filter((c) => c.method === 'stopIsolation')).toHaveLength(2)
  })
})
