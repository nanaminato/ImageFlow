import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslatePipe } from '../../../core/i18n/translate.pipe';
import { MatButtonModule } from '@angular/material/button';
import { PlanImportInput, PlanInput } from '../../../core/models/generation.models';
import { PromptPlanner } from '../components/prompt-planner/prompt-planner';
import { WorkspaceStore } from '../data-access/workspace.store';
import { WorkspaceViewState } from '../data-access/workspace-view-state';

@Component({
  selector: 'app-create-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslatePipe, RouterLink, PromptPlanner, MatButtonModule],
  template: `
    <section class="hero create-heading">
      <h1>{{ 'Create collection' | t }}</h1>
      <p>
        {{
          'Create a plan here, then review prompts and manage generation on their own pages.' | t
        }}
      </p>
    </section>
    <div class="create-layout">
      <app-prompt-planner
        [(theme)]="view.theme"
        [(count)]="view.count"
        [busy]="store.busy() || importing()"
        (create)="create($event)"
      />
      <section class="panel plan-import" aria-labelledby="plan-import-title">
        <div class="panel-titles">
          <h2 id="plan-import-title">{{ 'Import collection' | t }}</h2>
          <p>{{ 'Use prompts from a JSON file. Review the draft before queueing it.' | t }}</p>
        </div>
        <div class="plan-import-actions">
          <input #planFile type="file" accept=".json,application/json" hidden (change)="importFile(planFile)" />
          <button mat-stroked-button type="button" [disabled]="store.busy() || importing()" (click)="planFile.click()">
            {{ 'Choose JSON file' | t }}
          </button>
          <a href="collection-template.json" download>{{ 'Download template' | t }}</a>
        </div>
        @if (importError()) {
          <p class="error" role="alert">{{ importError() | t }}</p>
        }
      </section>
      <section class="management-overview" [attr.aria-label]="'Management overview' | t">
        <a routerLink="/prompts"
          ><strong>{{ store.plans().length }}</strong
          ><span>{{ 'Saved prompt plans' | t }}</span
          ><small>{{ 'Review and organize your plans' | t }} →</small></a
        >
        <a routerLink="/queue"
          ><strong>{{ store.jobs().length }}</strong
          ><span>{{ 'Generation jobs' | t }}</span
          ><small>{{ 'Inspect progress and control requests' | t }} →</small></a
        >
        <a routerLink="/gallery"
          ><strong>{{ store.images().length }}</strong
          ><span>{{ 'Generated images' | t }}</span
          ><small>{{ 'Browse and download your images' | t }} →</small></a
        >
      </section>
    </div>
  `,
})
export class CreatePage {
  readonly store = inject(WorkspaceStore);
  readonly view = inject(WorkspaceViewState);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  readonly importing = signal(false);
  readonly importError = signal('');

  async create(input: PlanInput): Promise<void> {
    if (await this.store.createPlan(input)) await this.openDraft();
  }

  async importFile(input: HTMLInputElement): Promise<void> {
    const file = input.files?.[0];
    input.value = '';
    if (!file || this.importing() || this.store.busy()) return;
    this.importError.set('');
    if (file.size > 1024 * 1024) {
      this.importError.set('The JSON file must be 1 MiB or smaller.');
      return;
    }

    this.importing.set(true);
    try {
      let plan: Partial<PlanImportInput> | null;
      try {
        plan = JSON.parse(await file.text());
      } catch {
        this.importError.set('Choose a valid JSON file.');
        return;
      }
      if (typeof plan?.theme !== 'string' || !plan.theme.trim() || plan.theme.length > 2000 ||
          !Array.isArray(plan.prompts) || plan.prompts.length < 1 || plan.prompts.length > 20 ||
          plan.prompts.some(prompt => typeof prompt !== 'string' || !prompt.trim() || prompt.length > 8000)) {
        this.importError.set('Provide a theme of up to 2,000 characters and 1–20 text prompts of up to 8,000 characters each.');
        return;
      }
      if (!this.destroyRef.destroyed &&
          await this.store.importPlan({ theme: plan.theme, prompts: plan.prompts })) {
        await this.openDraft();
      }
    } finally {
      this.importing.set(false);
    }
  }

  private async openDraft(): Promise<void> {
    if (!this.destroyRef.destroyed) {
      await this.router.navigate(['/prompts'], {
        queryParams: { plan: this.store.selectedPlanId() },
      });
    }
  }
}
