# Bringing a shop's stock in from a CSV file (D25)

For the person who sets up a new shop, together with the owner. Plan one evening after closing time. The page is **Stock → Import stock** (OWNER and ADMIN).

## 1. Prepare the masters
The import makes no categories, purities, stone types or suppliers by itself. Add them first, in the shop and in the practice client (step 3). The file names them by their **code**.

## 2. Fill the file
1. On the page press **Template** (Alt+T) and open the file in Excel. "Columns and your codes" on the page explains every column.
2. Set the columns `tag_no` and `huid` to the format **Text** before typing or pasting. Otherwise Excel turns a HUID like `100E03` into `1.00E+05` and loses it.
3. Keep the numbers of the old labels in `tag_no`. Leave the cell empty for pieces that need a new label.
4. If you have the net or fine weights in the old books, fill them in too. They are only compared with our calculation, and a difference shows a typing mistake.
5. Save as **CSV UTF-8**. With the other CSV format Gujarati and Hindi become question marks.
6. A piece with more than three kinds of stones is not for the file: enter it on the tag page.
7. At most 10,000 pieces and 5 MB per file. Split a larger stock, for example one file per category.

## 3. Practice first
1. Create a separate practice client: `client create --code … --name … --owner-login … --state-code …`. **Never** practise in the real shop: an import can't be undone.
2. Import the file there. **Check** (F8) lists every problem at once; "Download problems" gives the list for Excel. Correct the file, choose it again, check again.
3. Compare the sums per purity (pieces, gross, net, fine) with the old books. Look at the oldest and newest date: if days and months were swapped, it shows there.
4. Read the warnings. The most important one: **an old number that makes our own numbers jump**. `RG90001` typed instead of `RG09001` means that every new ring gets a number above 90001, for ever.

## 4. The real shop
1. Make a backup right before: `docker compose run --rm backup now` ([backup-restore.md](backup-restore.md)).
2. Close or cancel an open stock count. The import is refused while one is open.
3. Check the same file, compare the sums once more, then **Import** (F9, and F9 again).
4. "No answer from the server"? Press F9 again. Nothing is imported twice.
5. Under **Past imports** open the import and look at a few pieces with the label in your hand.

Counters may go on working. For some seconds a new tag with the same number prefix has to wait.

## A wrong file was imported
There is no undo button.

| Situation | What to do |
|---|---|
| A few pieces are wrong | Correct each on its tag page |
| Most are wrong, and nothing else was entered since | Restore the backup of step 4.1. **Everything** entered after it is lost |
| Most are wrong, and the shop already sold or entered something | Remove the wrong pieces one by one (Past imports lists them). A removed number can never be used again, so these pieces need new labels. Then import a corrected file with new numbers |
