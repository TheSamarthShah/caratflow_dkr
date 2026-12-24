import { Injectable } from '@angular/core';
import { PostedBillsState } from '../posted-bills/posted-bills.state';

/** The estimates list's own copy of the same memory: per client, user and branch, gone on sign-out. */
@Injectable({ providedIn: 'root' })
export class EstimatesState extends PostedBillsState {}
