import { Component, inject, signal } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { ClientLogService } from './core/services/client-log.service';

@Component({
  imports: [RouterOutlet],
  selector: 'app-root',
  styleUrl: './app.scss',
  templateUrl: './app.html',
})
export class App {
  protected readonly title = signal('caratflow-ui');
  private readonly clientLogs = inject(ClientLogService);
}
