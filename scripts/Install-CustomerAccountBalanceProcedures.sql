-- Install the balance procedures required by WebApplication1 account lookups.

-- Run against the SwiftFinancials application database. Existing procedures are kept.

SET ANSI_NULLS ON;

SET QUOTED_IDENTIFIER ON;

GO

IF OBJECT_ID(N'dbo.sp_CustomerAccountBalance', N'P') IS NULL
    EXEC sys.sp_executesql N'CREATE PROCEDURE [dbo].[sp_CustomerAccountBalance]
	-- Add the parameters for the stored procedure here
	@CustomerAccountID Varchar(100) = 0,
	@Type int = 0,
	@considerMaturityPeriodForInvestmentAccounts bit =0,
	@CutoffDate DateTime,
	@CustomerAccountType_TargetProductId Uniqueidentifier=null,
	@CustomerAccountType_ProductCode Int=null
AS
	Declare @Balance numeric(18,2)
	Declare @MinBalance numeric(18,2), @CustomerAccountID_Sniff uniqueidentifier=@CustomerAccountID,@CutoffDate_Sniff DateTime=@CutoffDate

BEGIN

	IF left(CAST(@CutoffDate_Sniff AS TIME),5) = ''00:00''
	BEGIN
		SET @CutoffDate_Sniff = (SELECT DATEADD(day, DATEDIFF(day, 0, @CutoffDate_Sniff), ''23:59:59''));
	END

	SET NOCOUNT ON;

	Declare @ProductID uniqueidentifier=@CustomerAccountType_TargetProductId,
			@Days int,
			@EndDate Datetime,
			@unMaturedAmount Numeric(18,2),
			@UnclearedCheques Numeric(18,2),
			@UnclearedChequesChartOfAccountID uniqueidentifier,
			@InterestReceivableChartOfAccountID Uniqueidentifier,
			@ChartOfAccountID UniqueIdentifier
			if @type=2
				begin
					set @InterestReceivableChartOfAccountID=(SELECT InterestReceivableChartOfAccountId FROM swiftfin_LoanProducts WHERE ID =@ProductID)
				end
			if @type=3
				begin
					set @InterestReceivableChartOfAccountID=(SELECT ChartOfAccountId FROM swiftfin_SystemGeneralLedgerAccountMappings WHERE SystemGeneralLedgerAccountCode =48832)
				end
	set @ChartOfAccountID= (
		SELECT case
		when @CustomerAccountType_ProductCode=1 then
		(select       ChartOfAccountId FROM swiftfin_SavingsProducts  WHERE        (id =@ProductID))
		when @CustomerAccountType_ProductCode=2 then
		(select       ChartOfAccountId FROM swiftfin_LoanProducts  WHERE        (id =@ProductID))
		when @CustomerAccountType_ProductCode=3 then
		(select       ChartOfAccountId FROM swiftfin_InvestmentProducts  WHERE        (id =@ProductID))
		end)
	set @UnclearedChequesChartOfAccountID=
						(
							  SELECT[ChartOfAccountId]
							  FROM [dbo].[swiftfin_SystemGeneralLedgerAccountMappings]
							  WHERE SystemGeneralLedgerAccountCode=48827
						)
	set @days=iif(@considerMaturityPeriodForInvestmentAccounts=1,(select MaturityPeriod from swiftfin_InvestmentProducts where id=@ProductID),0)
	set @unMaturedAmount=0
	set @Balance =
		CASE
			WHEN @Type=1 THEN ---Account Balance
				(
					SELECT        SUM(dbo.swiftfin_JournalEntries.Amount) AS Expr1
					FROM            dbo.swiftfin_JournalEntries
					WHERE        (dbo.swiftfin_JournalEntries.CustomerAccountId = @CustomerAccountID_Sniff)
					AND (dbo.swiftfin_JournalEntries.ChartOfAccountId in(@ChartOfAccountID,@UnclearedChequesChartOfAccountID))
					and CreatedDate<@CutoffDate_Sniff
				)
			when @type=2 then
			(		SELECT SUM(dbo.swiftfin_JournalEntries.Amount)
						FROM   dbo.swiftfin_JournalEntries
						WHERE CustomerAccountId =@CustomerAccountID_Sniff
						 and ChartOfAccountId =@InterestReceivableChartOfAccountID
						 and CreatedDate<@CutoffDate_Sniff
				)
				when @Type=3 then
				(		SELECT SUM(dbo.swiftfin_JournalEntries.Amount)
						FROM   dbo.swiftfin_JournalEntries
						WHERE CustomerAccountId =@CustomerAccountID_Sniff
						 and ChartOfAccountId =@InterestReceivableChartOfAccountID
						 and CreatedDate<@CutoffDate_Sniff
				)
			END
		select @Balance=
			CASE
			  WHEN @considerMaturityPeriodForInvestmentAccounts=1 THEN
					@Balance-@unMaturedAmount
			  ELSE
				    @Balance
			  END
	SELECT ISNULL(@Balance,0) as Balance
END';
GO

IF OBJECT_ID(N'dbo.sp_CustomerAccountBalanceAvailable', N'P') IS NULL
    EXEC sys.sp_executesql N'CREATE PROCEDURE [dbo].[sp_CustomerAccountBalanceAvailable]
	-- Add the parameters for the stored procedure here
	@CustomerAccountID UniqueIdentifier,
	@CutoffDate Datetime ,
	@CustomerAccountType_TargetProductId Uniqueidentifier,
	@CustomerAccountType_ProductCode Int,
	@CustomerAccountBranchId Uniqueidentifier
AS
	Declare @Balance numeric(18,2)
	Declare @MinBalance numeric(18,2),
	@SavingsChartOfAccountID UniqueIdentifier,
	@ProducID UniqueIdentifier=@CustomerAccountType_TargetProductId,
	@BranchId UniqueIdentifier=@CustomerAccountBranchId

BEGIN
	-- SET NOCOUNT ON added to prevent extra result sets from
	-- interfering with SELECT statements.
	SET NOCOUNT ON;

	SET @SavingsChartOfAccountID=(SELECT TOP 1 ChartOfAccountId FROM swiftfin_SavingsProducts where id=@ProducID)
	SET @CutoffDate=	(select DATEADD(day, DATEDIFF(day, 0, @CutoffDate), ''23:59:59''));
	SELECT @Balance =

				isnull((
						Select SUM(dbo.swiftfin_JournalEntries.Amount) ---Products_1.MinBalance
						FROM   dbo.swiftfin_JournalEntries WITH (NOLOCK)
						WHERE CustomerAccountId =@CustomerAccountId and ChartOfAccountId =@SavingsChartOfAccountID
						 and CreatedDate<=@CutoffDate

				),0)

	IF EXISTS (select 1 from swiftfin_SavingsProductExemptions where SavingsProductId=@ProducID and BranchId=@BranchId)
	BEGIN
		SET @MinBalance =  (SELECT TOP 1 MinimumBalance from swiftfin_SavingsProductExemptions where SavingsProductId=@ProducID and BranchId=@BranchId)
	END
	ELSE
	BEGIN
		SET @MinBalance = (select MinimumBalance from swiftfin_SavingsProducts where Id=@ProducID)
	END

	SET @MinBalance = ISNULL(@MinBalance,0)

	SET @Balance=@Balance-@MinBalance

	SELECT ISNULL(@Balance,0) as Balance
END';
GO
