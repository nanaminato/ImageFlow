import { TranslatePipe } from '../../../../core/i18n/translate.pipe';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatButtonModule } from '@angular/material/button';
import { MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { GatewayConfiguration, SettingsInput } from '../../../../core/models/generation.models';
import { WorkspaceStore } from '../../data-access/workspace.store';
import { EngineSettings } from './engine-settings';

@Component({
  selector: 'app-engine-settings-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TranslatePipe, EngineSettings, FormsModule, MatButtonModule, MatDialogModule, MatFormFieldModule, MatInputModule],
  templateUrl: './engine-settings-dialog.html',
})
export class EngineSettingsDialog {
  protected readonly store = inject(WorkspaceStore);
  private readonly dialogRef = inject(MatDialogRef<EngineSettingsDialog>);

  protected readonly editingGateway = signal(false);
  protected readonly editingProvider = signal(false);
  protected provider = 'Mock';
  protected providerUrl = '';
  protected providerKey = '';
  protected gatewayUrl = '';
  protected gatewayPromptModels = '';
  protected gatewayImageModels = '';

  constructor() {
    if (this.store.settings()?.providerSetupReason) {
      this.editProvider();
      this.provider = 'OpenAICompatible';
    }
  }

  protected editProvider() {
    const settings = this.store.settings();
    this.store.dismissError();
    this.provider = settings?.provider ?? 'Mock';
    this.providerUrl = settings?.gateway?.baseUrl ?? '';
    this.providerKey = '';
    this.editingProvider.set(true);
  }

  protected closeProvider() {
    this.store.dismissError();
    this.providerKey = '';
    this.editingProvider.set(false);
  }

  protected providerAddressChanged() {
    const normalized = (url: string) => url.trim().replace(/\/+$/, '');
    return normalized(this.providerUrl) !== normalized(this.store.settings()?.gateway?.baseUrl ?? '');
  }

  protected async saveProvider() {
    const saved = await this.store.configureProvider({
      provider: this.provider,
      baseUrl: this.provider === 'OpenAICompatible' ? this.providerUrl.trim() : undefined,
      apiKey: this.provider !== 'Mock' ? this.providerKey.trim() || undefined : undefined,
    });
    this.providerKey = '';
    if (saved) this.closeProvider();
  }

  protected editGateway(gateway: GatewayConfiguration) {
    this.store.dismissError();
    this.gatewayUrl = gateway.baseUrl;
    this.gatewayPromptModels = gateway.promptModels.join('\n');
    this.gatewayImageModels = gateway.imageModels.join('\n');
    this.editingGateway.set(true);
  }

  protected closeGateway() {
    this.store.dismissError();
    this.editingGateway.set(false);
  }

  protected async saveGateway() {
    const parseModels = (value: string) => value.split(/\s+/).filter(Boolean);
    if (await this.store.updateGateway({
      baseUrl: this.gatewayUrl.trim(),
      promptModels: parseModels(this.gatewayPromptModels),
      imageModels: parseModels(this.gatewayImageModels),
    })) this.closeGateway();
  }

  async save(input: SettingsInput): Promise<void> {
    await this.store.updateSettings(input);
    if (!this.store.busy() && !this.store.error()) this.dialogRef.close();
  }
}
