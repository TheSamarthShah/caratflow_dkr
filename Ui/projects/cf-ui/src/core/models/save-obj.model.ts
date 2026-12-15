export interface SaveObj<T> {
  add: T[];
  update: T[];
  delete: T[];
}

export function createEmptySaveObj<T>(): SaveObj<T> {
  return { add: [], update: [], delete: [] };
}

export function hasSaveChanges<T>(obj: SaveObj<T>): boolean {
  return obj.add.length > 0 || obj.update.length > 0 || obj.delete.length > 0;
}