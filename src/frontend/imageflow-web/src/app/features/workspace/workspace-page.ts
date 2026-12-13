import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { LanguageService } from '../../core/i18n/language.service';
import { ChangeDetectionStrategy, Component, Injector, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { filter, map, firstValueFrom } from 'rxjs';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog, MatDialogModule } from '@angular/material/dialog';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { EngineSettingsDialog } from './components/engine-settings/engine-settings-dialog';
import { DeletePlansDialog } from './components/delete-plans/delete-plans-dialog';
import { ItemDeletionResult } from '../../core/models/generation.models';
import { WorkspaceStore } from './data-access/workspace.store';
import { WorkspaceViewState } from './data-access/workspace-view-state';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';

@Component({
  selector: 'app-workspace-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  providers: [WorkspaceStore, WorkspaceViewState],
  imports: [
    TranslatePipe,
    MatButtonModule,
    MatDialogModule,
    MatProgressBarModule,
    RouterLink,
    RouterLinkActive,
    RouterOutlet,
  ],
  templateUrl: './workspace-page.html',
})
export class WorkspacePage {
  readonly i18n = inject(LanguageService);
  readonly store = inject(WorkspaceStore);
  readonly pendingFiles = signal(0);
  private readonly router = inject(Router);
  private readonly url = toSignal(
    this.router.events.pipe(
      filter((event) => event instanceof NavigationEnd),
      map((event) => event.urlAfterRedirects),
    ),
    { initialValue: this.router.url },
  );
  readonly pageLabel = computed(() => {
    const path = this.url().split('?')[0].split('/')[1];
    return (
      (
        {
          create: 'Create collection',
          prompts: 'Prompt management',
          queue: 'Queue management',
          gallery: 'Collection library',
        } as Record<string, string>
      )[path] ?? 'Workspace'
    );
  });
  private readonly dialog = inject(MatDialog);
  private readonly injector = inject(Injector);

  constructor() {
    let prompted = false;
    effect(() => {
      if (!prompted && this.store.settings()?.providerSetupReason && !this.store.busy()) {
        prompted = true;
        if (!this.dialog.openDialogs.length) untracked(() => this.openSettings());
      }
    });
  }

  openSettings(): void {
    this.dialog.open(EngineSettingsDialog, {
      width: '600px',
      maxWidth: 'calc(100vw - 2rem)',
      injector: this.injector,
      panelClass: 'settings-dialog-panel',
      autoFocus: 'first-heading',
    });
  }
  async openDeletion(): Promise<void> {
    if (this.store.busy() || this.dialog.openDialogs.length) return;
    this.store.dismissError();
    const result = await firstValueFrom(this.dialog.open<DeletePlansDialog, void, ItemDeletionResult>(DeletePlansDialog, {
      width: '680px', maxWidth: 'calc(100vw - 2rem)', injector: this.injector, autoFocus: 'button[mat-dialog-close]',
    }).afterClosed());
    if (!result) return;
    this.pendingFiles.set(result.pendingImageFiles);
    const tree = this.router.parseUrl(this.router.url);
    if (tree.queryParams['plan'] && !this.store.plans().some(p => p.id === tree.queryParams['plan'])) delete tree.queryParams['plan'];
    if (tree.queryParams['job'] && !this.store.jobs().some(j => j.id === tree.queryParams['job'])) delete tree.queryParams['job'];
    await this.router.navigateByUrl(tree);
  }
}
