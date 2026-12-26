/**
 * Runs the main process's asynchronous shutdown once. Repeated quit events while it is
 * running are held back; after it finishes, the next quit event is allowed through.
 */
export class ShutdownGuard {
  private state: 'idle' | 'running' | 'done' = 'idle'

  isDone(): boolean {
    return this.state === 'done'
  }

  /** Claims the shutdown. False when it was already started or finished. */
  begin(): boolean {
    if (this.state !== 'idle') return false
    this.state = 'running'
    return true
  }

  finish(): void {
    this.state = 'done'
  }
}
