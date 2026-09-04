-- Diff/Overlay model migration: wipe existing plan data + create override tables
BEGIN;

-- 1. Wipe all plan-tagged data (real budget preserved)
DELETE FROM "RecurringItemExceptions" WHERE "BudgetPlanId" IS NOT NULL;
DELETE FROM "Transfers" WHERE "BudgetPlanId" IS NOT NULL;
DELETE FROM "Incomes" WHERE "BudgetPlanId" IS NOT NULL;
DELETE FROM "Expenses" WHERE "BudgetPlanId" IS NOT NULL;
DELETE FROM "CreditCardAccounts" WHERE "Id" IN (SELECT "Id" FROM "Accounts" WHERE "BudgetPlanId" IS NOT NULL);
DELETE FROM "CheckingAccounts" WHERE "Id" IN (SELECT "Id" FROM "Accounts" WHERE "BudgetPlanId" IS NOT NULL);
DELETE FROM "SavingsAccounts" WHERE "Id" IN (SELECT "Id" FROM "Accounts" WHERE "BudgetPlanId" IS NOT NULL);
DELETE FROM "LoanAccounts" WHERE "Id" IN (SELECT "Id" FROM "Accounts" WHERE "BudgetPlanId" IS NOT NULL);
DELETE FROM "Accounts" WHERE "BudgetPlanId" IS NOT NULL;
DELETE FROM "Categories" WHERE "BudgetPlanId" IS NOT NULL;
DELETE FROM "BudgetPlans";

-- 2. Create AccountOverrides
CREATE TABLE "AccountOverrides" (
    "Id" serial PRIMARY KEY,
    "BudgetPlanId" integer NOT NULL,
    "AccountId" integer NOT NULL,
    "IsTombstone" boolean NOT NULL,
    "Name" text NULL,
    "Balance" numeric(18,2) NULL,
    "Description" text NULL,
    "IsActive" boolean NULL,
    "CreditLimit" numeric(18,2) NULL,
    "CurrentBalance" numeric(18,2) NULL,
    "StatementBalance" numeric(18,2) NULL,
    "LastStatementDate" timestamp with time zone NULL,
    "FixedRemaining" numeric(18,2) NULL,
    "FlexibleRemaining" numeric(18,2) NULL,
    "PaymentsPending" numeric(18,2) NULL,
    "PaymentDate" integer NULL,
    "StatementDay" integer NULL,
    "AutoPay" boolean NULL,
    "ProjectedBalance" numeric(18,2) NULL,
    "LoanBalance" numeric(18,2) NULL,
    "MonthlyPayment" numeric(18,2) NULL,
    "InterestRate" numeric(18,4) NULL,
    "PaymentDay" integer NULL,
    "LoanPaymentAccountId" integer NULL,
    "OverriddenFields" varchar(2000) NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "UpdatedDate" timestamp with time zone NULL,
    CONSTRAINT "FK_AccountOverrides_Accounts_AccountId"
        FOREIGN KEY ("AccountId") REFERENCES "Accounts"("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_AccountOverrides_BudgetPlans_BudgetPlanId"
        FOREIGN KEY ("BudgetPlanId") REFERENCES "BudgetPlans"("Id") ON DELETE CASCADE
);
CREATE INDEX "IX_AccountOverrides_AccountId" ON "AccountOverrides" ("AccountId");
CREATE UNIQUE INDEX "IX_AccountOverrides_BudgetPlanId_AccountId" ON "AccountOverrides" ("BudgetPlanId", "AccountId");

-- 3. Create ExpenseOverrides
CREATE TABLE "ExpenseOverrides" (
    "Id" serial PRIMARY KEY,
    "BudgetPlanId" integer NOT NULL,
    "ExpenseId" integer NOT NULL,
    "IsTombstone" boolean NOT NULL,
    "Name" text NULL,
    "Description" text NULL,
    "Amount" numeric(18,2) NULL,
    "StartDate" timestamp with time zone NULL,
    "EndDate" timestamp with time zone NULL,
    "Frequency" text NULL,
    "ExpenseType" text NULL,
    "AutoPay" boolean NULL,
    "IsActive" boolean NULL,
    "CategoryId" integer NULL,
    "PaymentAccountId" integer NULL,
    "OverriddenFields" varchar(2000) NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "UpdatedDate" timestamp with time zone NULL,
    CONSTRAINT "FK_ExpenseOverrides_BudgetPlans_BudgetPlanId"
        FOREIGN KEY ("BudgetPlanId") REFERENCES "BudgetPlans"("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_ExpenseOverrides_Expenses_ExpenseId"
        FOREIGN KEY ("ExpenseId") REFERENCES "Expenses"("Id") ON DELETE CASCADE
);
CREATE INDEX "IX_ExpenseOverrides_ExpenseId" ON "ExpenseOverrides" ("ExpenseId");
CREATE UNIQUE INDEX "IX_ExpenseOverrides_BudgetPlanId_ExpenseId" ON "ExpenseOverrides" ("BudgetPlanId", "ExpenseId");

-- 4. Create IncomeOverrides
CREATE TABLE "IncomeOverrides" (
    "Id" serial PRIMARY KEY,
    "BudgetPlanId" integer NOT NULL,
    "IncomeId" integer NOT NULL,
    "IsTombstone" boolean NOT NULL,
    "Name" text NULL,
    "Description" text NULL,
    "Amount" numeric(18,2) NULL,
    "StartDate" timestamp with time zone NULL,
    "EndDate" timestamp with time zone NULL,
    "Frequency" text NULL,
    "IsAutoPay" boolean NULL,
    "IsActive" boolean NULL,
    "CategoryId" integer NULL,
    "DepositAccountId" integer NULL,
    "OverriddenFields" varchar(2000) NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "UpdatedDate" timestamp with time zone NULL,
    CONSTRAINT "FK_IncomeOverrides_BudgetPlans_BudgetPlanId"
        FOREIGN KEY ("BudgetPlanId") REFERENCES "BudgetPlans"("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_IncomeOverrides_Incomes_IncomeId"
        FOREIGN KEY ("IncomeId") REFERENCES "Incomes"("Id") ON DELETE CASCADE
);
CREATE INDEX "IX_IncomeOverrides_IncomeId" ON "IncomeOverrides" ("IncomeId");
CREATE UNIQUE INDEX "IX_IncomeOverrides_BudgetPlanId_IncomeId" ON "IncomeOverrides" ("BudgetPlanId", "IncomeId");

-- 5. Create TransferOverrides
CREATE TABLE "TransferOverrides" (
    "Id" serial PRIMARY KEY,
    "BudgetPlanId" integer NOT NULL,
    "TransferId" integer NOT NULL,
    "IsTombstone" boolean NOT NULL,
    "Name" text NULL,
    "Description" text NULL,
    "Amount" numeric(18,2) NULL,
    "StartDate" timestamp with time zone NULL,
    "EndDate" timestamp with time zone NULL,
    "Frequency" text NULL,
    "Notes" text NULL,
    "IsAutoPay" boolean NULL,
    "UseDynamicAmount" boolean NULL,
    "DynamicAmountType" text NULL,
    "IsActive" boolean NULL,
    "CategoryId" integer NULL,
    "FromAccountId" integer NULL,
    "ToAccountId" integer NULL,
    "OverriddenFields" varchar(2000) NOT NULL,
    "CreatedDate" timestamp with time zone NOT NULL,
    "UpdatedDate" timestamp with time zone NULL,
    CONSTRAINT "FK_TransferOverrides_BudgetPlans_BudgetPlanId"
        FOREIGN KEY ("BudgetPlanId") REFERENCES "BudgetPlans"("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_TransferOverrides_Transfers_TransferId"
        FOREIGN KEY ("TransferId") REFERENCES "Transfers"("Id") ON DELETE CASCADE
);
CREATE INDEX "IX_TransferOverrides_TransferId" ON "TransferOverrides" ("TransferId");
CREATE UNIQUE INDEX "IX_TransferOverrides_BudgetPlanId_TransferId" ON "TransferOverrides" ("BudgetPlanId", "TransferId");

COMMIT;
